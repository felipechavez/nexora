using Livekit.Server.Sdk.Dotnet;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Channels;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Servers;

namespace Nexora.Api.Voice;

/// <summary>Datos de conexión para el navegador. El secreto de LiveKit nunca sale de la API.</summary>
/// <param name="E2ee">Modo del canal en este instante (booleano público, nunca la contraseña): el cliente aborta si no es el que esperaba.</param>
public sealed record VoiceTokenResponse(string Url, string Token, string Room, bool E2ee = false);
public sealed record VoiceChannelState(Guid ChannelId, long Version, IReadOnlyList<VoiceParticipant> Participants);
public sealed record SelfVoiceStateRequest(bool? SelfMute, bool? SelfDeaf);

public static class VoiceEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/servers/{serverId:guid}").RequireAuthorization();
        group.MapPost("/channels/{channelId:guid}/voice/token", IssueToken).RequireRateLimiting("voice");
        group.MapGet("/voice", List);
        group.MapPut("/voice/me", SetSelf).RequireRateLimiting("voice-state");
    }

    private static async Task<IResult> IssueToken(
        Guid serverId, Guid channelId, NexoraDbContext db, VoiceState state, VoiceCleanupService cleanup,
        IOptions<LiveKitOptions> livekit, TimeProvider time, System.Security.Claims.ClaimsPrincipal principal,
        ILogger<VoiceState> logger, CancellationToken ct)
    {
        var (member, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Member, ct);
        if (error is not null) return error;

        // Siempre también por servidor: un canal de otro servidor es inaccesible.
        var channel = await db.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == channelId && c.ServerId == serverId, ct);
        if (channel is null) return ApiResults.NotFound("El canal no existe.");
        if (channel.Type != ChannelType.Voice) return ApiResults.BadRequest("El canal no es de voz.");

        var o = livekit.Value;
        var userId = member!.UserId;
        var displayName = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).FirstAsync(ct);

        // Estado en Redis: si falla, la emisión continúa (LiveKit aplica igualmente el máximo de la sala).
        try
        {
            if (await state.CountAsync(channelId) >= o.MaxParticipantsPerRoom && !await state.IsInAsync(channelId, userId))
                return ApiResults.Conflict("La sala de voz está llena.");

            // Un usuario solo está en un canal de voz: al pedir el de otro, se le saca del anterior.
            // Se busca en el último token Y en el estado real (la clave del token puede haberse perdido).
            var previous = new HashSet<Guid>(await state.ChannelsOfAsync(userId));
            if (await state.SwapIssuedAsync(userId, channelId) is { } issued) previous.Add(issued);
            previous.Remove(channelId);
            foreach (var old in previous)
            {
                var oldServer = await db.Channels.AsNoTracking().Where(c => c.Id == old).Select(c => (Guid?)c.ServerId).FirstOrDefaultAsync(ct);
                if (oldServer is { } oldServerId)
                {
                    // Primero se anota (misma BD) y luego se intenta: si LiveKit no responde, lo reintenta la reconciliación.
                    var row = VoiceCleanup.RemoveUser(oldServerId, userId, old, time);
                    db.VoiceCleanups.Add(row);
                    await db.SaveChangesAsync(ct);
                    await cleanup.TryNowAsync([row]);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "No se pudo comprobar el estado de voz del usuario {UserId}.", userId);
        }

        // Con silencio de servidor, el token no permite publicar micrófono (sí escuchar y, si quiere, compartir pantalla).
        var serverMuted = await db.VoiceMutes.AsNoTracking().AnyAsync(m => m.ServerId == serverId && m.UserId == userId, ct);
        List<string> sources = serverMuted ? ["screen_share", "screen_share_audio"] : ["microphone", "screen_share", "screen_share_audio"];

        var room = VoiceRooms.NameOf(channelId);
        var jwt = new AccessToken(o.ApiKey, o.ApiSecret)
            .WithIdentity(userId.ToString())
            .WithName(displayName)
            .WithTtl(TimeSpan.FromMinutes(Math.Max(1, o.TokenMinutes)))
            .WithGrants(new VideoGrants
            {
                RoomJoin = true,
                Room = room,
                CanSubscribe = true,
                CanPublish = true,
                // Sin camera ni data: la cámara no existe en el producto y los datos no se usan.
                CanPublishSources = sources,
                CanPublishData = false,
                CanUpdateOwnMetadata = false,
            })
            // LiveKit aplica el máximo al crear la sala (la primera conexión la crea con esta configuración).
            .WithRoomConfig(new RoomConfiguration { MaxParticipants = (uint)Math.Max(1, o.MaxParticipantsPerRoom) })
            .ToJwt();
        return Results.Ok(new VoiceTokenResponse(o.PublicUrl, jwt, room, channel.E2ee));
    }

    private static async Task<IResult> List(
        Guid serverId, NexoraDbContext db, VoiceState state, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Member, ct);
        if (error is not null) return error;

        var channels = await db.Channels.AsNoTracking().Where(c => c.ServerId == serverId && c.Type == ChannelType.Voice)
            .OrderBy(c => c.Position).ThenBy(c => c.Name).ThenBy(c => c.Id).Select(c => c.Id).ToListAsync(ct);
        var states = await Task.WhenAll(channels.Select(state.GetAsync));
        return Results.Ok(channels.Select((id, i) => new VoiceChannelState(id, states[i].Version, states[i].Participants)));
    }

    private static async Task<IResult> SetSelf(
        Guid serverId, SelfVoiceStateRequest request, NexoraDbContext db, VoiceState state, VoiceEventPublisher events,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (member, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Member, ct);
        if (error is not null) return error;

        var errors = new ValidationErrors();
        if (request.SelfMute is null) errors.Add("selfMute", "Es obligatorio.");
        if (request.SelfDeaf is null) errors.Add("selfDeaf", "Es obligatorio.");
        if (errors.Any) return errors.ToResult();

        var channels = await db.Channels.AsNoTracking().Where(c => c.ServerId == serverId && c.Type == ChannelType.Voice)
            .Select(c => c.Id).ToListAsync(ct);
        var inside = await Task.WhenAll(channels.Select(c => state.IsInAsync(c, member!.UserId)));
        var channelId = channels.Where((_, i) => inside[i]).Select(c => (Guid?)c).FirstOrDefault();
        if (channelId is null) return ApiResults.Conflict("No estás en un canal de voz de este servidor.");

        // Ensordecerse implica silenciarse.
        var deaf = request.SelfDeaf!.Value;
        var result = await state.SetSelfAsync(channelId.Value, member!.UserId, request.SelfMute!.Value || deaf, deaf);
        if (result.Changed) await events.PublishAsync(serverId, channelId.Value, result);
        return Results.NoContent();
    }
}
