namespace Nexora.Api.Voice;

/// <summary>Nombre de la sala de LiveKit de un canal de voz. Deriva solo del ID del canal: no lleva datos personales.</summary>
public static class VoiceRooms
{
    private const string Prefix = "voice-";

    public static string NameOf(Guid channelId) => $"{Prefix}{channelId:N}";

    public static bool TryParse(string? roomName, out Guid channelId)
    {
        channelId = Guid.Empty;
        return roomName is not null && roomName.StartsWith(Prefix, StringComparison.Ordinal)
            && Guid.TryParseExact(roomName.AsSpan(Prefix.Length), "N", out channelId);
    }
}
