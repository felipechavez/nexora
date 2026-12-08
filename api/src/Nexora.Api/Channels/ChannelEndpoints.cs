using Microsoft.EntityFrameworkCore;
using Nexora.Api.Attachments;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;
using Nexora.Api.Voice;

namespace Nexora.Api.Channels;

public sealed record CreateChannelRequest(string? Name, ChannelType? Type, int? Position, bool? E2ee = null);
public sealed record UpdateChannelRequest(string? Name, int? Position, bool? E2ee = null);
public sealed record ChannelResponse(Guid Id, Guid ServerId, string Name, ChannelType Type, int Position, bool E2ee = false);

public static class ChannelEndpoints
{
    private const int MaxPosition = 10_000;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/servers/{serverId:guid}/channels").RequireAuthorization();
        group.MapGet("", List);
        group.MapPost("", Create);
        group.MapPatch("/{channelId:guid}", Update);
        group.MapDelete("/{channelId:guid}", Delete);
    }

    private static ChannelResponse ToResponse(Channel c) => new(c.Id, c.ServerId, c.Name, c.Type, c.Position, c.E2ee);

    private static async Task<IResult> List(
        Guid serverId, NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Member, ct);
        if (error is not null) return error;

        var channels = await db.Channels.AsNoTracking().Where(c => c.ServerId == serverId)
            .OrderBy(c => c.Position).ThenBy(c => c.Name).ThenBy(c => c.Id).ToListAsync(ct);
        return Results.Ok(channels.Select(ToResponse));
    }

    private static async Task<IResult> Create(
        Guid serverId, CreateChannelRequest request, NexoraDbContext db, RealtimeNotifier notifier,
        System.Security.Claims.ClaimsPrincipal principal, TimeProvider time, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var errors = new ValidationErrors();
        var name = errors.Name("name", request.Name, 100);
        if (request.Type is null || !Enum.IsDefined(request.Type.Value))
            errors.Add("type", "El tipo debe ser Text o Voice.");
        if (request.Position is < 0 or > MaxPosition)
            errors.Add("position", $"La posición debe estar entre 0 y {MaxPosition}.");
        if (request.E2ee == true && request.Type != ChannelType.Voice)
            errors.Add("e2ee", "El cifrado de extremo a extremo solo se aplica a canales de voz.");
        if (errors.Any) return errors.ToResult();

        var position = request.Position ??
            (await db.Channels.Where(c => c.ServerId == serverId).MaxAsync(c => (int?)c.Position, ct) ?? -1) + 1;
        var channel = new Channel
        {
            Id = Guid.NewGuid(), ServerId = serverId, Name = name, Type = request.Type!.Value,
            Position = Math.Min(position, MaxPosition), E2ee = request.E2ee == true, CreatedAt = time.GetUtcNow(),
        };
        db.Channels.Add(channel);
        await db.SaveChangesAsync(ct);
        await notifier.PublishAsync(serverId, ChatEvents.ChannelCreated, new ChannelEvent(serverId, ToResponse(channel)));
        return Results.Created($"/api/servers/{serverId}/channels/{channel.Id}", ToResponse(channel));
    }

    private static async Task<IResult> Update(
        Guid serverId, Guid channelId, UpdateChannelRequest request, NexoraDbContext db, RealtimeNotifier notifier,
        VoiceCleanupService voice, TimeProvider time, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var errors = new ValidationErrors();
        var name = request.Name is null ? null : errors.Name("name", request.Name, 100);
        if (request.Position is < 0 or > MaxPosition)
            errors.Add("position", $"La posición debe estar entre 0 y {MaxPosition}.");
        if (errors.Any) return errors.ToResult();

        // Siempre se filtra también por servidor: un canal de otro servidor es inaccesible.
        var channel = await db.Channels.FirstOrDefaultAsync(c => c.Id == channelId && c.ServerId == serverId, ct);
        if (channel is null) return ApiResults.NotFound("El canal no existe.");

        if (request.E2ee is not null && channel.Type != ChannelType.Voice)
        {
            errors.Add("e2ee", "El cifrado de extremo a extremo solo se aplica a canales de voz.");
            return errors.ToResult();
        }

        if (name is not null) channel.Name = name;
        if (request.Position is not null) channel.Position = request.Position.Value;
        // Cambiar el modo con gente dentro la dejaría con medios sin cifrar (o sin poder descifrar): se cierra la sala
        // (outbox en la misma transacción) y vuelven a entrar con el modo correcto.
        VoiceCleanup? cleanup = null;
        if (request.E2ee is { } e2ee && e2ee != channel.E2ee)
        {
            channel.E2ee = e2ee;
            cleanup = VoiceCleanup.DeleteRoom(serverId, channelId, time, force: true);
            db.VoiceCleanups.Add(cleanup);
        }
        await db.SaveChangesAsync(ct);
        await notifier.PublishAsync(serverId, ChatEvents.ChannelUpdated, new ChannelEvent(serverId, ToResponse(channel)));
        if (cleanup is not null) await voice.TryNowAsync([cleanup]);
        return Results.Ok(ToResponse(channel));
    }

    private static async Task<IResult> Delete(
        Guid serverId, Guid channelId, NexoraDbContext db, RealtimeNotifier notifier, VoiceCleanupService voice, TimeProvider time,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        VoiceCleanup? cleanup = null;
        int deleted;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // Los objetos de S3 de sus adjuntos se borran después, por el servicio de limpieza.
            await ObjectDeletionQueue.EnqueueAsync(db,
                db.Attachments.Where(a => a.ChannelId == channelId && db.Channels.Any(c => c.Id == channelId && c.ServerId == serverId))
                    .Select(a => a.ObjectKey),
                time.GetUtcNow(), ct);
            // Un canal de voz deja una sala en LiveKit: se anota en la misma transacción y se borra después.
            if (await db.Channels.AnyAsync(c => c.Id == channelId && c.ServerId == serverId && c.Type == ChannelType.Voice, ct))
            {
                cleanup = VoiceCleanup.DeleteRoom(serverId, channelId, time);
                db.VoiceCleanups.Add(cleanup);
                await db.SaveChangesAsync(ct);
            }
            deleted = await db.Channels.Where(c => c.Id == channelId && c.ServerId == serverId).ExecuteDeleteAsync(ct);
            if (deleted > 0) await tx.CommitAsync(ct);
        }
        if (deleted == 0) return ApiResults.NotFound("El canal no existe.");
        await notifier.PublishAsync(serverId, ChatEvents.ChannelDeleted, new ChannelDeletedEvent(serverId, channelId));
        if (cleanup is not null) await voice.TryNowAsync([cleanup]);
        return Results.NoContent();
    }
}
