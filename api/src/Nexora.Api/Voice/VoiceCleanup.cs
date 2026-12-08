using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Common;
using Nexora.Api.Data;

namespace Nexora.Api.Voice;

/// <summary>
/// Outbox de limpiezas en LiveKit. Se inserta en la MISMA transacción que la operación que las exige (expulsar,
/// abandonar, borrar un canal o un servidor) para no perderlas si LiveKit no responde. Según los campos:
/// <list type="bullet">
/// <item>UserId y ChannelId: sacar al usuario de la sala de ese canal.</item>
/// <item>UserId sin ChannelId: sacar al usuario de TODAS las salas de voz del servidor.</item>
/// <item>ChannelId sin UserId: borrar la sala del canal (con <c>Force</c>, también si el canal sigue existiendo: desconecta a todos).</item>
/// </list>
/// <c>Force</c> (desconexión por moderación): la fila se aplica aunque el usuario siga siendo miembro y aunque su último
/// token sea de ese canal; solo se descarta si el canal ya no existe.
/// Todas son idempotentes. Sin claves foráneas: la fila debe sobrevivir al borrado del servidor o del usuario.
/// </summary>
public class VoiceCleanup
{
    public Guid Id { get; set; }
    public Guid ServerId { get; set; }
    public Guid? ChannelId { get; set; }
    public Guid? UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public bool Force { get; set; }

    public static VoiceCleanup RemoveUser(Guid serverId, Guid userId, Guid? channelId, TimeProvider time, bool force = false) =>
        new() { Id = Guid.NewGuid(), ServerId = serverId, UserId = userId, ChannelId = channelId, CreatedAt = time.GetUtcNow(), Force = force };

    /// <param name="force">Cierra la sala aunque el canal siga existiendo (cambio del cifrado de extremo a extremo).</param>
    public static VoiceCleanup DeleteRoom(Guid serverId, Guid channelId, TimeProvider time, bool force = false) =>
        new() { Id = Guid.NewGuid(), ServerId = serverId, ChannelId = channelId, CreatedAt = time.GetUtcNow(), Force = force };
}

/// <summary>
/// Aplica las limpiezas pendientes. Inline (tras la petición, con tope de espera) y en segundo plano (reintento).
/// Una fila solo se borra cuando todas sus llamadas a LiveKit han ido bien.
/// </summary>
public sealed class VoiceCleanupService(
    IServiceScopeFactory scopes, ILiveKitRooms rooms, VoiceState state, VoiceEventPublisher events,
    IOptions<LiveKitOptions> options, TimeProvider time, ILogger<VoiceCleanupService> logger)
{
    private TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(1, options.Value.RequestTimeoutSeconds));

    /// <summary>Intenta las limpiezas ya guardadas, sin esperar más del tope. Nunca lanza: lo que falle lo reintenta la reconciliación.</summary>
    public async Task TryNowAsync(IEnumerable<VoiceCleanup> pending)
    {
        var list = pending.ToList();
        if (list.Count == 0) return;
        try
        {
            await Task.WhenAll(list.Select(c => ProcessAsync(c.Id, c.ServerId, c.ChannelId, c.UserId, c.Force, CancellationToken.None)))
                .WaitAsync(Timeout);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Las limpiezas de voz no terminaron a tiempo; se reintentarán.");
        }
    }

    /// <summary>Reintenta toda la outbox y descarta lo que lleva demasiado tiempo fallando. Devuelve cuántas filas ha resuelto.</summary>
    public async Task<int> RetryAllAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexoraDbContext>();
        var cutoff = time.GetUtcNow().AddHours(-Math.Max(1, options.Value.CleanupRetentionHours));
        var expired = await db.VoiceCleanups.Where(c => c.CreatedAt < cutoff).ExecuteDeleteAsync(ct);
        if (expired > 0) logger.LogWarning("Se descartaron {Count} limpiezas de voz que llevaban demasiado tiempo fallando.", expired);

        var pending = await db.VoiceCleanups.AsNoTracking().OrderBy(c => c.CreatedAt).Take(100)
            .Select(c => new { c.Id, c.ServerId, c.ChannelId, c.UserId, c.Force }).ToListAsync(ct);
        var done = 0;
        foreach (var item in pending)
            if (await ProcessAsync(item.Id, item.ServerId, item.ChannelId, item.UserId, item.Force, ct)) done++;
        return done;
    }

    /// <summary>
    /// ¿Sigue procediendo la limpieza? Con LiveKit caído la fila puede aplicarse mucho después: no debe expulsar a quien
    /// ya volvió al servidor o a ese canal (su último token es el de ese canal) ni borrar una sala cuyo canal existe.
    /// </summary>
    private async Task<bool> StillAppliesAsync(
        NexoraDbContext db, Guid serverId, Guid? channelId, Guid? userId, bool force, CancellationToken ct)
    {
        if (userId is { } user)
        {
            if (force) return channelId is not { } forced || await db.Channels.AsNoTracking().AnyAsync(c => c.Id == forced, ct);
            var isMember = await db.Members.AsNoTracking().AnyAsync(m => m.ServerId == serverId && m.UserId == user, ct);
            if (channelId is not { } channel) return !isMember;
            if (!await db.Channels.AsNoTracking().AnyAsync(c => c.Id == channel, ct)) return false; // sala ya borrada
            if (!isMember) return true;
            try { return await state.GetIssuedAsync(user) != channel; }
            catch (Exception ex) when (ex is not OperationCanceledException) { return true; } // sin Redis, se aplica
        }
        if (channelId is not { } room) return false;
        var exists = await db.Channels.AsNoTracking().AnyAsync(c => c.Id == room, ct);
        return force ? exists : !exists;
    }

    private async Task<bool> ProcessAsync(Guid id, Guid serverId, Guid? channelId, Guid? userId, bool force, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NexoraDbContext>();
            if (await StillAppliesAsync(db, serverId, channelId, userId, force, cts.Token))
            {
                if (userId is { } user) await RemoveUserAsync(serverId, user, channelId, cts.Token);
                else if (channelId is { } channel) await DeleteRoomAsync(serverId, channel, force, cts.Token);
            }
            await db.VoiceCleanups.Where(c => c.Id == id).ExecuteDeleteAsync(CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falló una limpieza de voz del servidor {ServerId}; se reintentará.", serverId);
            return false;
        }
    }

    private async Task RemoveUserAsync(Guid serverId, Guid userId, Guid? channelId, CancellationToken ct)
    {
        List<Guid> channels;
        if (channelId is { } one) channels = [one];
        else
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NexoraDbContext>();
            channels = await db.Channels.AsNoTracking()
                .Where(c => c.ServerId == serverId && c.Type == Channels.ChannelType.Voice).Select(c => c.Id).ToListAsync(ct);
        }

        // En paralelo: un servidor con varios canales no multiplica la espera.
        await Task.WhenAll(channels.Select(async channel =>
        {
            await rooms.RemoveParticipantAsync(VoiceRooms.NameOf(channel), userId.ToString(), ct);
            // Se refleja ya en el estado visible; el webhook participant_left posterior no cambia nada más.
            var result = await state.LeaveAsync(channel, userId, sid: null);
            if (result.Changed) await events.PublishAsync(serverId, channel, result);
        }));
    }

    private async Task DeleteRoomAsync(Guid serverId, Guid channelId, bool force, CancellationToken ct)
    {
        await rooms.DeleteRoomAsync(VoiceRooms.NameOf(channelId), ct);
        var result = await state.ClearAsync(channelId);
        // El canal sigue existiendo: los demás clientes deben ver la sala vacía (si se borra el canal, ya reciben ChannelDeleted).
        if (force && result.Changed) await events.PublishAsync(serverId, channelId, result);
    }
}
