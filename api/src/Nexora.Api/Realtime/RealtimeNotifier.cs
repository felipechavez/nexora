using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Common;
using Nexora.Api.Data;

namespace Nexora.Api.Realtime;

/// <summary>
/// Difunde eventos y mantiene los grupos de SignalR. Los fallos de Redis no deben deshacer una operación ya
/// confirmada en la base de datos: se registran (solo IDs) y la petición continúa.
/// <para>
/// Ninguna operación espera sin límite. Con el backplane de Redis, una operación de grupo sobre una conexión que no
/// está en esta instancia se publica y espera un ack de ~30 s; si la conexión ya no existe, nunca llega. Por eso cada
/// operación tiene un tope (<see cref="PresenceOptions.GroupOperationTimeoutSeconds"/>), las de varias conexiones van
/// en paralelo y la que caduca se da por muerta (se olvida de Redis). Lo que quede mal lo corrigen el reconciliador
/// de grupos y la outbox de revocaciones.
/// </para>
/// </summary>
public sealed class RealtimeNotifier(
    IHubContext<ChatHub> hub, RealtimeState state, IServiceScopeFactory scopes, IOptions<PresenceOptions> presence,
    ILogger<RealtimeNotifier> logger)
{
    private TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(1, presence.Value.GroupOperationTimeoutSeconds));

    public static string GroupName(Guid serverId) => $"server:{serverId:N}";

    /// <summary>Espera como mucho <see cref="Timeout"/>; si caduca, la operación sigue en segundo plano y su fallo se observa.</summary>
    private async Task BoundedAsync(Task operation, CancellationToken ct = default)
    {
        _ = operation.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        await operation.WaitAsync(Timeout, ct);
    }

    /// <summary>Envía el evento a todas las conexiones del servidor.</summary>
    public async Task PublishAsync(Guid serverId, string eventName, object payload)
    {
        try
        {
            await BoundedAsync(hub.Clients.Group(GroupName(serverId)).SendAsync(eventName, payload));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo difundir {Event} al servidor {ServerId}.", eventName, serverId);
        }
    }

    public async Task AddConnectionAsync(string connectionId, Guid serverId, CancellationToken ct = default)
    {
        // Se anota ANTES de añadir: así nunca hay una pertenencia sin rastro. Si el alta falla, se desanota.
        await state.TrackGroupAsync(connectionId, serverId);
        try
        {
            await BoundedAsync(hub.Groups.AddToGroupAsync(connectionId, GroupName(serverId), ct), ct);
        }
        catch
        {
            try { await state.UntrackGroupAsync(connectionId, serverId); } catch { /* sin Redis no hay nada más que hacer */ }
            throw;
        }
    }

    public async Task RemoveConnectionAsync(string connectionId, Guid serverId, CancellationToken ct = default)
    {
        await BoundedAsync(hub.Groups.RemoveFromGroupAsync(connectionId, GroupName(serverId), ct), ct);
        await state.UntrackGroupAsync(connectionId, serverId);
    }

    /// <summary>
    /// Ejecuta la operación sobre cada conexión en paralelo. Un fallo no afecta a las demás; si una caduca (sin ack),
    /// se olvida de Redis para que no quede registrada una conexión muerta.
    /// </summary>
    private async Task ForEachConnectionAsync(
        Guid userId, Guid serverId, IEnumerable<string> connections, Func<string, Task> operation, string what)
    {
        await Task.WhenAll(connections.Select(async connectionId =>
        {
            try
            {
                await operation(connectionId);
            }
            catch (TimeoutException)
            {
                logger.LogWarning("Sin respuesta al {What} la conexión {ConnectionId} del usuario {UserId} en el servidor {ServerId}; se olvida.",
                    what, connectionId, userId, serverId);
                try { await state.ForgetConnectionAsync(connectionId, userId); } catch { /* el TTL la elimina */ }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "No se pudo {What} una conexión del usuario {UserId} en el servidor {ServerId}.", what, userId, serverId);
            }
        }));
    }

    /// <summary>Añade las conexiones abiertas del usuario al grupo del servidor (invitación o registro).</summary>
    public async Task UserJoinedServerAsync(Guid userId, Guid serverId)
    {
        try
        {
            var connections = await state.GetConnectionsAsync(userId);
            await ForEachConnectionAsync(userId, serverId, connections, c => AddConnectionAsync(c, serverId), "añadir al grupo");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "No se pudieron añadir las conexiones del usuario {UserId} al servidor {ServerId}.", userId, serverId);
        }
    }

    /// <summary>
    /// El usuario deja el servidor (expulsión o abandono): sus conexiones salen del grupo de inmediato, y solo después
    /// se difunde MemberLeft al resto. Un expulsado recibe además su propio MemberLeft directamente, para que su UI
    /// lo sepa (con <paramref name="banned"/> si es un veto); quien abandona no lo recibe.
    /// </summary>
    public async Task MemberLeftAsync(Guid serverId, Guid userId, bool notifyUser, bool banned = false)
    {
        try
        {
            var connections = await state.GetConnectionsAsync(userId);
            await ForEachConnectionAsync(userId, serverId, connections, c => RemoveConnectionAsync(c, serverId), "sacar del grupo");

            var payload = new MemberLeftEvent(serverId, userId);
            await BoundedAsync(hub.Clients.Group(GroupName(serverId)).SendAsync(ChatEvents.MemberLeft, payload));
            // Solo el afectado sabe que es un veto (el grupo recibe banned=false).
            if (notifyUser && connections.Length > 0)
                await BoundedAsync(hub.Clients.Clients(connections).SendAsync(ChatEvents.MemberLeft, payload with { Banned = banned }));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "No se pudo sacar al usuario {UserId} del servidor {ServerId}.", userId, serverId);
        }
    }

    /// <summary>Avisa de ServerDeleted a las conexiones de los miembros y las saca del grupo.</summary>
    public async Task ServerDeletedAsync(Guid serverId, IEnumerable<Guid> memberIds)
    {
        try
        {
            var all = new List<(Guid UserId, string ConnectionId)>();
            foreach (var userId in memberIds)
                all.AddRange((await state.GetConnectionsAsync(userId)).Select(c => (userId, c)));
            if (all.Count > 0)
                await BoundedAsync(hub.Clients.Clients(all.Select(c => c.ConnectionId).ToList())
                    .SendAsync(ChatEvents.ServerDeleted, new ServerDeletedEvent(serverId)));

            await Task.WhenAll(all.GroupBy(c => c.UserId).Select(g =>
                ForEachConnectionAsync(g.Key, serverId, g.Select(c => c.ConnectionId), c => RemoveConnectionAsync(c, serverId), "sacar del grupo")));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "No se pudo difundir el borrado del servidor {ServerId}.", serverId);
        }
    }

    /// <summary>
    /// Difunde UserUpdated a los grupos de los servidores del usuario. <paramref name="serverIds"/> permite pasar los
    /// servidores ya conocidos (borrado de cuenta: las membresías ya no existen). Si no hay ninguno, el evento va solo a las
    /// conexiones del propio usuario.
    /// </summary>
    public async Task PublishUserUpdatedAsync(Guid userId, IReadOnlyCollection<Guid>? serverIds = null)
    {
        try
        {
            string displayName;
            Guid? avatarId;
            List<Guid> groups;
            using (var scope = scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NexoraDbContext>();
                var profile = await db.Users.AsNoTracking().Where(u => u.Id == userId)
                    .Select(u => new { u.DisplayName, u.AvatarId }).FirstOrDefaultAsync();
                if (profile is null) return;
                (displayName, avatarId) = (profile.DisplayName, profile.AvatarId);
                groups = serverIds?.ToList() ?? await db.Members.AsNoTracking().Where(m => m.UserId == userId)
                    .Select(m => m.ServerId).ToListAsync();
            }

            var payload = new UserUpdatedEvent(userId, displayName, avatarId);
            if (groups.Count > 0)
            {
                await BoundedAsync(hub.Clients.Groups(groups.Select(GroupName).ToList()).SendAsync(ChatEvents.UserUpdated, payload));
                return;
            }
            var connections = await state.GetConnectionsAsync(userId);
            if (connections.Length > 0)
                await BoundedAsync(hub.Clients.Clients(connections).SendAsync(ChatEvents.UserUpdated, payload));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo difundir UserUpdated del usuario {UserId}.", userId);
        }
    }

    /// <summary>
    /// Cierra las conexiones del usuario abiertas en ESTA instancia, en el acto (el stamp del JWT ya no vale). Las de otras
    /// instancias las cierra la reconciliación periódica.
    /// </summary>
    public Task DisconnectUserAsync(Guid userId)
    {
        try
        {
            state.AbortLocalWhere((id, _) => id == userId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudieron cerrar las conexiones del usuario {UserId}.", userId);
        }
        return Task.CompletedTask;
    }

    /// <summary>Difunde el cambio de presencia a los grupos de todos los servidores del usuario.</summary>
    public async Task PublishPresenceAsync(Guid userId, bool online)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NexoraDbContext>();
            var groups = await db.Members.AsNoTracking().Where(m => m.UserId == userId)
                .Select(m => m.ServerId).ToListAsync();
            if (groups.Count == 0) return;
            await BoundedAsync(hub.Clients.Groups(groups.Select(GroupName).ToList())
                .SendAsync(ChatEvents.PresenceChanged, new PresenceEvent(userId, online)));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo difundir la presencia del usuario {UserId}.", userId);
        }
    }
}
