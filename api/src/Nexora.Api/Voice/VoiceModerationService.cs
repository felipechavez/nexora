using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Channels;
using Nexora.Api.Common;
using Nexora.Api.Data;

namespace Nexora.Api.Voice;

/// <summary>
/// Aplica EN VIVO la moderación de voz sobre LiveKit y el estado visible. Lo persistido (tabla VoiceMutes) manda: si LiveKit
/// o Redis fallan al aplicarlo, no se deshace nada; el webhook participant_joined y la reconciliación periódica lo
/// vuelven a aplicar. Nunca lanza (salvo <see cref="StopScreenAsync"/>, que informa del fallo porque no hay estado que lo reaplique).
/// </summary>
public sealed class VoiceModerationService(
    ILiveKitRooms rooms, VoiceState state, VoiceEventPublisher events, IServiceScopeFactory scopes,
    IOptions<LiveKitOptions> options, ILogger<VoiceModerationService> logger)
{
    private TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(1, options.Value.RequestTimeoutSeconds));

    /// <summary>Canales de voz del servidor donde el usuario está ahora (según el estado visible en Redis).</summary>
    public async Task<List<Guid>> ChannelsOfUserAsync(Guid serverId, Guid userId)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexoraDbContext>();
        var channels = await db.Channels.AsNoTracking().Where(c => c.ServerId == serverId && c.Type == ChannelType.Voice)
            .Select(c => c.Id).ToListAsync();
        var inside = await Task.WhenAll(channels.Select(c => state.IsInAsync(c, userId)));
        return [.. channels.Where((_, i) => inside[i])];
    }

    /// <summary>Concede o retira el micrófono a un participante concreto. Devuelve false si LiveKit no respondió.</summary>
    public async Task<bool> TrySetMicrophoneAsync(Guid channelId, Guid userId, bool allowed)
    {
        try
        {
            using var cts = new CancellationTokenSource(Timeout);
            await rooms.SetPublishPermissionsAsync(VoiceRooms.NameOf(channelId), userId.ToString(), allowed, null, cts.Token);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo aplicar el permiso de micrófono del usuario {UserId} en el canal {ChannelId}; se reintentará.", userId, channelId);
            return false;
        }
    }

    /// <summary>Silencio de servidor puesto o quitado: permiso en LiveKit y <c>serverMuted</c> en el estado de los canales donde esté.</summary>
    public async Task ApplyServerMuteAsync(Guid serverId, Guid userId, bool muted)
    {
        List<Guid> channels;
        try { channels = await ChannelsOfUserAsync(serverId, userId); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "No se pudo localizar al usuario {UserId} en las salas del servidor {ServerId}; lo aplicará la reconciliación.", userId, serverId);
            return;
        }

        await Task.WhenAll(channels.Select(async channel =>
        {
            await TrySetMicrophoneAsync(channel, userId, !muted);
            try
            {
                var result = await state.SetServerMutedAsync(channel, userId, muted);
                if (result.Changed) await events.PublishAsync(serverId, channel, result);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "No se pudo reflejar el silencio de servidor del usuario {UserId} en el canal {ChannelId}.", userId, channel);
            }
        }));
    }

    public enum StopScreenResult { Stopped, NotInVoice, Failed }

    /// <summary>Retira en vivo la pantalla compartida (y su audio) hasta que el usuario pida otro token.</summary>
    public async Task<StopScreenResult> StopScreenAsync(Guid serverId, Guid userId)
    {
        try
        {
            var channels = await ChannelsOfUserAsync(serverId, userId);
            if (channels.Count == 0) return StopScreenResult.NotInVoice;
            using var cts = new CancellationTokenSource(Timeout);
            await Task.WhenAll(channels.Select(c =>
                rooms.SetPublishPermissionsAsync(VoiceRooms.NameOf(c), userId.ToString(), null, false, cts.Token)));
            return StopScreenResult.Stopped;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo cortar la pantalla compartida del usuario {UserId} en el servidor {ServerId}.", userId, serverId);
            return StopScreenResult.Failed;
        }
    }
}
