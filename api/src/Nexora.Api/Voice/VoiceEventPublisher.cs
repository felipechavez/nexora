using Nexora.Api.Realtime;

namespace Nexora.Api.Voice;

/// <summary>Difunde el estado de un canal de voz al grupo del servidor (con el mismo tope de espera que el resto de eventos).</summary>
public sealed class VoiceEventPublisher(RealtimeNotifier notifier)
{
    public Task PublishAsync(Guid serverId, Guid channelId, VoiceApplyResult state) =>
        notifier.PublishAsync(serverId, ChatEvents.VoiceStateChanged,
            new VoiceStateEvent(serverId, channelId, state.Version, state.Participants));
}
