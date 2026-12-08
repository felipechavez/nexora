using Livekit.Server.Sdk.Dotnet;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Channels;
using Nexora.Api.Common;
using Nexora.Api.Data;

namespace Nexora.Api.Voice;

public static class VoiceWebhookEndpoint
{
    public static void Map(IEndpointRouteBuilder app) =>
        // Sin sesión de usuario: la autenticación es la firma de LiveKit (JWT con el sha256 del cuerpo).
        app.MapPost("/api/livekit/webhook", Handle).AllowAnonymous();

    private static async Task<IResult> Handle(
        HttpRequest request, WebhookReceiver receiver, VoiceWebhookHandler handler, IOptions<LiveKitOptions> options,
        ILogger<VoiceWebhookHandler> logger, CancellationToken ct)
    {
        var max = Math.Max(1024, options.Value.WebhookMaxBodyBytes);
        if (request.ContentLength > max) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        // La firma cubre los bytes exactos del cuerpo: se leen sin reinterpretarlos, con tope.
        using var body = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (body.Length + read > max) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            body.Write(buffer, 0, read);
        }

        WebhookEvent evt;
        try
        {
            var header = request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header)) throw new InvalidOperationException();
            evt = receiver.Receive(body.ToArray(), header, skipAuth: false, ignoreUnknownFields: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Sin detalles: ni el cuerpo ni la cabecera (que lleva un JWT) se registran.
            logger.LogWarning("Webhook de LiveKit rechazado: firma ausente o no válida ({Reason}).", ex.GetType().Name);
            return ApiResults.Unauthorized("No autenticado", "La firma del webhook no es válida.");
        }

        try
        {
            await handler.HandleAsync(evt, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 500: LiveKit reintenta el webhook. La reconciliación periódica es la red de seguridad.
            logger.LogError(ex, "No se pudo procesar el webhook {Event} de LiveKit.", evt.Event);
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }
        return Results.Ok();
    }
}

/// <summary>
/// Traduce los webhooks de LiveKit (participant_joined, participant_left, room_finished, track_published, track_unpublished de pantalla) a estado de voz y a
/// VoiceStateChanged. Las identidades son IDs de usuario: lo que no sea un miembro del servidor del canal se ignora
/// (y se saca de la sala). Es idempotente y tolera desorden; la reconciliación corrige lo que se pierda.
/// </summary>
public sealed class VoiceWebhookHandler(
    IServiceScopeFactory scopes, VoiceState state, VoiceEventPublisher events, VoiceCleanupService cleanup,
    VoiceModerationService moderation, TimeProvider time, ILogger<VoiceWebhookHandler> logger)
{
    public async Task HandleAsync(WebhookEvent evt, CancellationToken ct)
    {
        if (evt.Event is not ("participant_joined" or "participant_left" or "room_finished" or "track_published" or "track_unpublished")) return;
        // De las pistas solo importa la de pantalla; el resto de fuentes se ignora sin tocar Redis ni la BD.
        if (evt.Event is "track_published" or "track_unpublished" && evt.Track?.Source != TrackSource.ScreenShare) return;
        if (!VoiceRooms.TryParse(evt.Room?.Name, out var channelId)) return;

        // Reenvío de un webhook ya procesado: se ignora (se marca solo tras procesarlo bien, para que el reintento de LiveKit funcione).
        var eventId = evt.Id;
        if (!string.IsNullOrEmpty(eventId) && await SafeAsync(() => state.WebhookSeenAsync(eventId))) return;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexoraDbContext>();
        var serverId = await db.Channels.AsNoTracking().Where(c => c.Id == channelId && c.Type == ChannelType.Voice)
            .Select(c => (Guid?)c.ServerId).FirstOrDefaultAsync(ct);
        if (serverId is null)
        {
            await state.ClearAsync(channelId); // canal borrado: no debe quedar estado
            return;
        }

        switch (evt.Event)
        {
            case "room_finished":
                await PublishAsync(serverId.Value, channelId, await state.ClearAsync(channelId));
                break;
            case "participant_joined":
                await JoinedAsync(db, serverId.Value, channelId, evt.Participant, ct);
                break;
            case "track_published" or "track_unpublished":
                if (Guid.TryParse(evt.Participant?.Identity, out var sharer))
                    await PublishAsync(serverId.Value, channelId, await state.SetScreenSharingAsync(
                        channelId, sharer, evt.Event == "track_published", evt.Participant!.Sid, evt.Track!.Sid));
                break;
            case "participant_left":
                if (Guid.TryParse(evt.Participant?.Identity, out var leaving))
                    await PublishAsync(serverId.Value, channelId, await state.LeaveAsync(channelId, leaving, evt.Participant!.Sid));
                break;
        }
        if (!string.IsNullOrEmpty(eventId)) await SafeAsync(() => state.MarkWebhookAsync(eventId));
    }

    private Task PublishAsync(Guid serverId, Guid channelId, VoiceApplyResult result) =>
        result.Changed ? events.PublishAsync(serverId, channelId, result) : Task.CompletedTask;

    private async Task JoinedAsync(NexoraDbContext db, Guid serverId, Guid channelId, ParticipantInfo? participant, CancellationToken ct)
    {
        if (participant is null || !Guid.TryParse(participant.Identity, out var userId)) return;

        var displayName = await db.Members.AsNoTracking().Where(m => m.ServerId == serverId && m.UserId == userId)
            .Select(m => m.User.DisplayName).FirstOrDefaultAsync(ct);

        // Quien ya no es miembro (token anterior a la expulsión) o usa un token superado por otro canal no se registra y se echa.
        var issued = await SafeAsync(() => state.GetIssuedAsync(userId));
        if (displayName is null || (issued is { } latest && latest != channelId))
        {
            await EvictAsync(db, serverId, channelId, userId, ct);
            return;
        }

        var joinedAt = participant.JoinedAtMs > 0 ? participant.JoinedAtMs : time.GetUtcNow().ToUnixTimeMilliseconds();
        // Silencio de servidor: el token pudo emitirse antes de ponerlo, así que se aplica al entrar.
        var muted = await db.VoiceMutes.AsNoTracking().AnyAsync(m => m.ServerId == serverId && m.UserId == userId, ct);
        await PublishAsync(serverId, channelId, await state.JoinAsync(channelId, userId, displayName, participant.Sid, joinedAt, muted));
        if (muted) await moderation.TrySetMicrophoneAsync(channelId, userId, allowed: false);
    }

    private async Task EvictAsync(NexoraDbContext db, Guid serverId, Guid channelId, Guid userId, CancellationToken ct)
    {
        // Se anota antes de intentarlo: si LiveKit no responde, lo reintenta la reconciliación.
        var row = VoiceCleanup.RemoveUser(serverId, userId, channelId, time);
        db.VoiceCleanups.Add(row);
        await db.SaveChangesAsync(ct);
        await cleanup.TryNowAsync([row]);
        logger.LogInformation("Se expulsó de la sala del canal {ChannelId} al usuario {UserId} (no autorizado).", channelId, userId);
    }

    private static async Task<T?> SafeAsync<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch { return default; } // sin Redis no hay deduplicación ni control de token superado: se sigue
    }
}
