using Microsoft.Extensions.Options;
using Nexora.Api.Common;

namespace Nexora.Api.Realtime;

/// <summary>Latido de las conexiones de esta instancia y limpieza de las de instancias caídas.</summary>
public sealed class PresenceHeartbeatService(
    RealtimeState state, RealtimeNotifier notifier, IOptions<PresenceOptions> options, ILogger<PresenceHeartbeatService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.Value.HeartbeatSeconds)));
        while (await WaitAsync(timer, stoppingToken))
            await RunOnceAsync();
    }

    public async Task RunOnceAsync()
    {
        try
        {
            foreach (var userId in await state.SweepDeadAsync())
                await notifier.PublishPresenceAsync(userId, false);
            await state.HeartbeatAsync();
            foreach (var userId in await state.ReapAsync())
                await notifier.PublishPresenceAsync(userId, false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falló el latido de presencia.");
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }
}
