using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Auth;
using Nexora.Api.Channels;
using Nexora.Api.Common;
using Nexora.Api.Data;

namespace Nexora.Api.Realtime;

/// <summary>
/// Hub «/hubs/chat». Los mensajes se envían por REST; el hub solo difunde eventos (ver <see cref="ChatEvents"/>)
/// y recibe «escribiendo». El JWT llega por «Authorization» o, para WebSocket/SSE, por «access_token» en la query.
/// La conexión se cierra cuando caduca el JWT con el que se abrió: el cliente debe reconectar con un token nuevo.
/// </summary>
[Authorize]
public sealed class ChatHub(NexoraDbContext db, RealtimeState state, RealtimeNotifier notifier, TimeProvider time) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var userId = Context.User!.GetUserId();
        var connectionId = Context.ConnectionId;
        var joined = new HashSet<Guid>();
        try
        {
            // Primero se registra la conexión (así el expulsor la ve) y después se leen las membresías: si el
            // usuario entra a un servidor a la vez que conecta, o bien la lectura ya lo ve, o bien
            // UserJoinedServerAsync ya ve la conexión.
            var becameOnline = await state.RegisterAsync(
                connectionId, userId, Context.ConnectionAborted, Context.Abort, Context.User!.FindFirst(SessionValidator.StampClaim)?.Value);
            foreach (var serverId in await ReadMembershipsAsync(userId))
            {
                await notifier.AddConnectionAsync(connectionId, serverId, Context.ConnectionAborted);
                joined.Add(serverId);
            }

            // Segunda lectura, ya dentro de los grupos: si alguien fue expulsado mientras tanto, su RemoveFromGroup
            // pudo llegar ANTES que nuestro AddToGroup y no tener efecto. Aquí se corrige.
            var current = await ReadMembershipsAsync(userId);
            foreach (var serverId in joined.Except(current).ToList())
            {
                await notifier.RemoveConnectionAsync(connectionId, serverId, Context.ConnectionAborted);
                joined.Remove(serverId);
            }
            foreach (var serverId in current.Except(joined).ToList())
            {
                await notifier.AddConnectionAsync(connectionId, serverId, Context.ConnectionAborted);
                joined.Add(serverId);
            }

            CloseWhenTokenExpires();
            if (becameOnline) await notifier.PublishPresenceAsync(userId, true);
            await Clients.Caller.SendAsync(ChatEvents.Ready, new ReadyEvent(current), Context.ConnectionAborted);
            await base.OnConnectedAsync();
        }
        catch
        {
            // SignalR no llama a OnDisconnectedAsync si OnConnectedAsync falla: una conexión fallida no puede
            // quedar registrada (el latido la mantendría «online» para siempre) ni en ningún grupo.
            await AbandonAsync(userId, connectionId, joined);
            throw;
        }
    }

    private async Task AbandonAsync(Guid userId, string connectionId, IEnumerable<Guid> joined)
    {
        foreach (var serverId in joined)
        {
            try { await notifier.RemoveConnectionAsync(connectionId, serverId); }
            catch { /* la reconciliación periódica lo corrige */ }
        }
        try
        {
            if (await state.UnregisterAsync(connectionId, userId))
                await notifier.PublishPresenceAsync(userId, false);
        }
        catch { /* el latido limpia lo que quede: la conexión local ya no se renueva */ }
    }

    private Task<List<Guid>> ReadMembershipsAsync(Guid userId) =>
        db.Members.AsNoTracking().Where(m => m.UserId == userId).Select(m => m.ServerId)
            .ToListAsync(Context.ConnectionAborted);

    /// <summary>Un JWT caducado o filtrado no puede escuchar sin límite: se corta al llegar su «exp».</summary>
    private void CloseWhenTokenExpires()
    {
        if (!long.TryParse(Context.User!.FindFirst("exp")?.Value, out var exp)) return;
        var remaining = DateTimeOffset.FromUnixTimeSeconds(exp) - time.GetUtcNow();
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        if (remaining > TimeSpan.FromDays(7)) return;

        var context = Context;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(remaining, context.ConnectionAborted); }
            catch (OperationCanceledException) { return; }
            context.Abort();
        });
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = Context.User!.GetUserId();
        try
        {
            if (await state.UnregisterAsync(Context.ConnectionId, userId))
                await notifier.PublishPresenceAsync(userId, false);
        }
        catch
        {
            // La conexión ya no está en el estado local (UnregisterAsync lo quita primero): el latido deja de
            // renovarla y caduca en Redis. No se propaga para no ensuciar el cierre.
        }
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Avisa al resto del servidor de que el usuario escribe. Se valida antes de consumir ningún límite:
    /// como máximo uno cada 3 s por usuario y canal, y un tope por usuario sumando todos los canales.
    /// </summary>
    public async Task Typing(Guid serverId, Guid channelId)
    {
        var userId = Context.User!.GetUserId();
        if (!await state.TryConsumeTypingBudgetAsync(userId)) return;

        var displayName = await db.Members.AsNoTracking()
            .Where(m => m.ServerId == serverId && m.UserId == userId)
            .Select(m => m.User.DisplayName).FirstOrDefaultAsync(Context.ConnectionAborted);
        if (displayName is null) throw new HubException("El servidor no existe.");

        var isText = await db.Channels.AnyAsync(
            c => c.Id == channelId && c.ServerId == serverId && c.Type == ChannelType.Text, Context.ConnectionAborted);
        if (!isText) throw new HubException("El canal no existe o no es de texto.");

        if (!await state.TryAcquireTypingSlotAsync(userId, channelId)) return;
        await Clients.GroupExcept(RealtimeNotifier.GroupName(serverId), Context.ConnectionId)
            .SendAsync(ChatEvents.Typing, new TypingEvent(serverId, channelId, new UserRef(userId, displayName)));
    }
}
