using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Data;

namespace Nexora.Api.Realtime;

/// <summary>
/// Red de seguridad: cada <c>Presence:ReconcileSeconds</c> compara los grupos de las conexiones de ESTA instancia
/// con las membresías de la base de datos y corrige las diferencias (una expulsión cuyo RemoveFromGroup falló
/// porque Redis no respondía, o una entrada que no llegó a añadir la conexión). Además aplica la outbox
/// MembershipRevocations, que no depende de ningún estado en Redis. Hace una sola consulta por pasada,
/// agrupada por usuario, no una por conexión.
/// </summary>
public sealed class GroupReconciliationService(
    RealtimeState state, RealtimeNotifier notifier, IServiceScopeFactory scopes, IOptions<PresenceOptions> options, TimeProvider time,
    ILogger<GroupReconciliationService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.Value.ReconcileSeconds)));
        while (await WaitAsync(timer, stoppingToken))
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falló la reconciliación de grupos.");
            }
        }
    }

    /// <summary>
    /// Una pasada. Devuelve cuántas correcciones conocidas ha hecho (las bajas por revocación se repiten en cada
    /// pasada de la ventana y no se cuentan).
    /// </summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexoraDbContext>();
        var now = time.GetUtcNow();
        var cutoff = now.AddMinutes(-options.Value.RevocationWindowMinutes);

        // Las revocaciones antiguas ya no pueden afectar a ninguna conexión viva (el JWT con que se abrió caducó).
        await db.MembershipRevocations.Where(r => r.RevokedAt < cutoff).ExecuteDeleteAsync(ct);

        var connections = state.LocalConnections;
        if (connections.Count == 0) return 0;

        var userIds = connections.Select(c => c.Value).Distinct().ToList();

        // Sesiones invalidadas (cambio de contraseña, cierre de todas las sesiones, borrado de cuenta) cuya conexión vive en
        // esta instancia: DisconnectUserAsync solo alcanza las de la instancia que atendió la petición.
        var stamps = (await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                .Select(u => new { u.Id, u.SecurityStamp, u.DeletedAt }).ToListAsync(ct))
            .ToDictionary(u => u.Id, u => u.DeletedAt is null ? u.SecurityStamp : null);
        // Un usuario ausente de «stamps» (conexión abierta después de la lectura) no se toca: lo revisará la siguiente pasada.
        // Los borrados sí están, con valor null, y se abortan.
        var staleAborted = state.AbortLocalWhere((userId, stamp) =>
            stamps.TryGetValue(userId, out var current) && !SessionValidator.StampMatches(current, stamp));

        var rows = await db.Members.AsNoTracking().Where(m => userIds.Contains(m.UserId))
            .Select(m => new { m.UserId, m.ServerId }).ToListAsync(ct);
        var desiredByUser = rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Select(r => r.ServerId).ToHashSet());

        // Outbox: bajas recientes. Se aplican aunque la anotación de Redis se haya perdido.
        var revoked = (await db.MembershipRevocations.AsNoTracking()
                .Where(r => userIds.Contains(r.UserId) && r.RevokedAt >= cutoff)
                .Select(r => new { r.UserId, r.ServerId }).Distinct().ToListAsync(ct))
            .GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Select(r => r.ServerId).ToHashSet());

        var fixes = staleAborted;
        foreach (var (connectionId, userId) in connections)
        {
            try
            {
                var desired = desiredByUser.GetValueOrDefault(userId) ?? [];
                var tracked = await state.GetTrackedGroupsAsync(connectionId);

                foreach (var serverId in tracked.Except(desired))
                {
                    // La lectura inicial puede estar vieja (alguien acaba de unirse): se comprueba otra vez al quitar.
                    if (await IsMemberAsync(db, userId, serverId, ct)) continue;
                    await notifier.RemoveConnectionAsync(connectionId, serverId, ct);
                    fixes++;
                }
                foreach (var serverId in (revoked.GetValueOrDefault(userId) ?? []).Except(desired).Except(tracked))
                {
                    if (await IsMemberAsync(db, userId, serverId, ct)) continue;
                    await notifier.RemoveConnectionAsync(connectionId, serverId, ct);
                }
                foreach (var serverId in desired.Except(tracked))
                {
                    // Y antes de añadir: una expulsión posterior a la lectura no debe deshacerse.
                    if (!await IsMemberAsync(db, userId, serverId, ct)) continue;
                    await notifier.AddConnectionAsync(connectionId, serverId, ct);
                    fixes++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "No se pudo reconciliar una conexión del usuario {UserId}.", userId);
            }
        }
        return fixes;
    }

    private static Task<bool> IsMemberAsync(NexoraDbContext db, Guid userId, Guid serverId, CancellationToken ct) =>
        db.Members.AsNoTracking().AnyAsync(m => m.UserId == userId && m.ServerId == serverId, ct);

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }
}
