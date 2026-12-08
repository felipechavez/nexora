using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Channels;
using Nexora.Api.Common;
using Nexora.Api.Data;

namespace Nexora.Api.Voice;

/// <summary>
/// Red de seguridad del estado de voz. Cada <c>LiveKit:ReconcileSeconds</c>:
/// <list type="number">
/// <item>reintenta la outbox VoiceCleanups (expulsiones, abandonos y borrados que LiveKit no llegó a aplicar);</item>
/// <item>compara con ListParticipants las salas con estado en Redis y las que LiveKit tiene abiertas: corrige el
/// estado (webhooks perdidos o desordenados), saca de la sala a quien ya no es miembro y borra las salas de canales que no existen.</item>
/// </list>
/// Entre instancias, una sola hace cada pasada (bloqueo en Redis).
/// </summary>
public sealed class VoiceReconciliationService(
    VoiceState state, VoiceEventPublisher events, VoiceCleanupService cleanup, VoiceModerationService moderation, ILiveKitRooms rooms,
    IServiceScopeFactory scopes, IOptions<LiveKitOptions> options, ILogger<VoiceReconciliationService> logger) : BackgroundService
{
    private TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(1, options.Value.RequestTimeoutSeconds));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.Value.ReconcileSeconds)));
        while (await WaitAsync(timer, stoppingToken))
        {
            try
            {
                // Entre instancias, una sola hace la pasada de cada intervalo.
                var lockTtl = TimeSpan.FromMilliseconds(Math.Max(500, options.Value.ReconcileSeconds * 500));
                if (await state.TryLockReconcileAsync(lockTtl)) await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falló la reconciliación de voz.");
            }
        }
    }

    /// <summary>Una pasada. Devuelve cuántas correcciones ha hecho en el estado de voz.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await cleanup.RetryAllAsync(ct);

        var channels = (await state.ActiveChannelsAsync()).ToHashSet();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            foreach (var room in await rooms.ListRoomsAsync(cts.Token))
                if (VoiceRooms.TryParse(room, out var id)) channels.Add(id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Sin la lista de salas se reconcilian solo las que tienen estado.
            logger.LogWarning(ex, "No se pudo listar las salas de LiveKit.");
        }

        var fixes = 0;
        foreach (var channelId in channels)
        {
            try
            {
                fixes += await ReconcileAsync(channelId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "No se pudo reconciliar la sala del canal {ChannelId}.", channelId);
            }
        }
        return fixes;
    }

    private async Task<int> ReconcileAsync(Guid channelId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexoraDbContext>();
        var serverId = await db.Channels.AsNoTracking().Where(c => c.Id == channelId && c.Type == ChannelType.Voice)
            .Select(c => (Guid?)c.ServerId).FirstOrDefaultAsync(ct);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        var room = VoiceRooms.NameOf(channelId);
        if (serverId is null)
        {
            // Sala de un canal que ya no existe: se borra y no queda estado.
            await rooms.DeleteRoomAsync(room, cts.Token);
            await state.ClearAsync(channelId);
            return 1;
        }

        // El estado se lee ANTES de listar: quien entre entre medias no está en la foto y no se le puede quitar por error.
        var before = (await state.GetAsync(channelId)).Participants.Select(p => p.UserId).ToHashSet();
        var live = await rooms.ListParticipantsAsync(room, cts.Token);

        var userIds = live.Select(p => Guid.TryParse(p.Identity, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();
        var members = await db.Members.AsNoTracking().Where(m => m.ServerId == serverId && userIds.Contains(m.UserId))
            .Select(m => new { m.UserId, m.User.DisplayName }).ToDictionaryAsync(m => m.UserId, m => m.DisplayName, ct);

        // Silencios de servidor vigentes entre los presentes: el permiso en LiveKit y el estado visible deben coincidir con ellos.
        var muted = (await db.VoiceMutes.AsNoTracking().Where(m => m.ServerId == serverId && userIds.Contains(m.UserId))
            .Select(m => m.UserId).ToListAsync(ct)).ToHashSet();

        var fixes = 0;
        VoiceApplyResult? last = null;
        var present = new HashSet<Guid>();
        foreach (var participant in live)
        {
            if (Guid.TryParse(participant.Identity, out var userId) && members.TryGetValue(userId, out var displayName))
            {
                present.Add(userId);
                var isMuted = muted.Contains(userId);
                var result = await state.JoinAsync(channelId, userId, displayName, participant.Sid, participant.JoinedAtMs, isMuted);
                if (result.Changed) { last = result; fixes++; }
                var flag = await state.SetServerMutedAsync(channelId, userId, isMuted);
                if (flag.Changed) { last = flag; fixes++; }
                if (isMuted == participant.MicrophoneAllowed && await moderation.TrySetMicrophoneAsync(channelId, userId, !isMuted)) fixes++;
                // Las pistas reales mandan sobre lo que dijeran los webhooks de pistas (perdidos o desordenados).
                var screen = await state.ForceScreenSharingAsync(channelId, userId, participant.Sid, participant.ScreenTrackSid);
                if (screen.Changed) { last = screen; fixes++; }
            }
            else
            {
                // No es miembro (o la identidad no es de un usuario): fuera de la sala.
                await rooms.RemoveParticipantAsync(room, participant.Identity, cts.Token);
                fixes++;
            }
        }
        foreach (var gone in before.Except(present))
        {
            var result = await state.LeaveAsync(channelId, gone, sid: null);
            if (result.Changed) { last = result; fixes++; }
        }

        if (last is not null) await events.PublishAsync(serverId.Value, channelId, last);
        return fixes;
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }
}
