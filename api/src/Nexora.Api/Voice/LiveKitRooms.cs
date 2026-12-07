using Livekit.Server.Sdk.Dotnet;
using Microsoft.Extensions.Options;
using Nexora.Api.Common;

namespace Nexora.Api.Voice;

/// <summary>Participante de una sala, tal y como lo informa LiveKit.</summary>
/// <summary><c>ScreenTrackSid</c>: sid de su pista de vídeo de pantalla compartida publicada (null si no transmite).</summary>
public sealed record LiveKitParticipant(string Identity, string Sid, long JoinedAtMs, string? ScreenTrackSid = null);

/// <summary>
/// Operaciones sobre las salas de LiveKit (RoomService). Es una interfaz para poder sustituirla en las pruebas.
/// Todas son idempotentes: sacar a quien no está o borrar una sala que no existe NO es un error.
/// </summary>
public interface ILiveKitRooms
{
    Task RemoveParticipantAsync(string room, string identity, CancellationToken ct);
    Task DeleteRoomAsync(string room, CancellationToken ct);
    Task<IReadOnlyList<LiveKitParticipant>> ListParticipantsAsync(string room, CancellationToken ct);
    /// <summary>Nombres de todas las salas existentes (LiveKit solo las mantiene mientras tienen gente o dentro de su plazo de vacía).</summary>
    Task<IReadOnlyList<string>> ListRoomsAsync(CancellationToken ct);
}

public sealed class LiveKitRooms : ILiveKitRooms
{
    private readonly RoomServiceClient _client;

    public LiveKitRooms(IOptions<LiveKitOptions> options, IHttpClientFactory http)
    {
        var o = options.Value;
        _client = new RoomServiceClient(o.Url, o.ApiKey, o.ApiSecret, http.CreateClient("livekit"));
    }

    private static bool IsNotFound(Exception ex) =>
        ex is TwirpException { Status: 404 } or Twirp.Exception { Type: Twirp.ErrorCode.Not_Found };

    public async Task RemoveParticipantAsync(string room, string identity, CancellationToken ct)
    {
        try
        {
            await _client.RemoveParticipant(new RoomParticipantIdentity { Room = room, Identity = identity }).WaitAsync(ct);
        }
        catch (Exception ex) when (IsNotFound(ex)) { }
    }

    public async Task DeleteRoomAsync(string room, CancellationToken ct)
    {
        try
        {
            await _client.DeleteRoom(new DeleteRoomRequest { Room = room }).WaitAsync(ct);
        }
        catch (Exception ex) when (IsNotFound(ex)) { }
    }

    public async Task<IReadOnlyList<LiveKitParticipant>> ListParticipantsAsync(string room, CancellationToken ct)
    {
        try
        {
            var response = await _client.ListParticipants(new ListParticipantsRequest { Room = room }).WaitAsync(ct);
            return [.. response.Participants.Select(p =>
                new LiveKitParticipant(p.Identity, p.Sid, p.JoinedAtMs > 0 ? p.JoinedAtMs : p.JoinedAt * 1000,
                    p.Tracks.FirstOrDefault(t => t.Source == TrackSource.ScreenShare)?.Sid))];
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            return [];
        }
    }

    public async Task<IReadOnlyList<string>> ListRoomsAsync(CancellationToken ct)
    {
        var response = await _client.ListRooms(new ListRoomsRequest()).WaitAsync(ct);
        // NumParticipants solo cuenta a quien ya tiene la conexión de medios activa: se listan todas.
        return [.. response.Rooms.Select(r => r.Name)];
    }
}
