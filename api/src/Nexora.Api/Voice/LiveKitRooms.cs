using Livekit.Server.Sdk.Dotnet;
using Microsoft.Extensions.Options;
using Nexora.Api.Common;

namespace Nexora.Api.Voice;

/// <summary>Participante de una sala, tal y como lo informa LiveKit.</summary>
/// <summary><c>ScreenTrackSid</c>: sid de su pista de vídeo de pantalla compartida publicada (null si no transmite).
/// <c>MicrophoneAllowed</c>: su permiso actual en LiveKit permite publicar micrófono (false con un silencio de servidor aplicado).</summary>
public sealed record LiveKitParticipant(
    string Identity, string Sid, long JoinedAtMs, string? ScreenTrackSid = null, bool MicrophoneAllowed = true);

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
    /// <summary>
    /// Cambia EN VIVO lo que el participante puede publicar, sin tocar el resto de sus permisos: <paramref name="microphone"/> y
    /// <paramref name="screenShare"/> (pantalla y su audio) permiten (true), deniegan (false) o dejan como están (null).
    /// Quitar el micrófono también silencia sus pistas de micrófono ya publicadas. Quien no está en la sala no es un error.
    /// </summary>
    Task SetPublishPermissionsAsync(string room, string identity, bool? microphone, bool? screenShare, CancellationToken ct);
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
                    p.Tracks.FirstOrDefault(t => t.Source == TrackSource.ScreenShare)?.Sid,
                    EffectiveSources(p.Permission).Contains(TrackSource.Microphone)))];
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            return [];
        }
    }

    private static readonly TrackSource[] AllSources =
        [TrackSource.Camera, TrackSource.Microphone, TrackSource.ScreenShare, TrackSource.ScreenShareAudio];

    /// <summary>Fuentes que el permiso deja publicar: sin CanPublish ninguna; sin lista explícita, todas.</summary>
    private static HashSet<TrackSource> EffectiveSources(ParticipantPermission? permission)
    {
        if (permission is null) return [.. AllSources];
        if (!permission.CanPublish) return [];
        return permission.CanPublishSources.Count == 0 ? [.. AllSources] : [.. permission.CanPublishSources];
    }

    public async Task SetPublishPermissionsAsync(
        string room, string identity, bool? microphone, bool? screenShare, CancellationToken ct)
    {
        try
        {
            var info = await _client.GetParticipant(new RoomParticipantIdentity { Room = room, Identity = identity }).WaitAsync(ct);
            var sources = EffectiveSources(info.Permission);
            void Set(bool? allow, params TrackSource[] which)
            {
                if (allow is null) return;
                foreach (var source in which)
                    if (allow.Value) sources.Add(source); else sources.Remove(source);
            }
            Set(microphone, TrackSource.Microphone);
            Set(screenShare, TrackSource.ScreenShare, TrackSource.ScreenShareAudio);

            var permission = info.Permission?.Clone() ?? new ParticipantPermission { CanSubscribe = true };
            // Se restringe por fuentes; una lista vacía en LiveKit significa «todas», así que sin ninguna se retira CanPublish.
            permission.CanPublish = sources.Count > 0;
            permission.CanPublishSources.Clear();
            permission.CanPublishSources.AddRange(AllSources.Where(sources.Contains));
            await _client.UpdateParticipant(new UpdateParticipantRequest { Room = room, Identity = identity, Permission = permission }).WaitAsync(ct);

            if (microphone == false)
            {
                // Red de seguridad: si LiveKit conserva una pista de micrófono publicada, se silencia en el servidor.
                foreach (var track in info.Tracks.Where(t => t.Source == TrackSource.Microphone && !t.Muted))
                {
                    try
                    {
                        await _client.MutePublishedTrack(new MuteRoomTrackRequest { Room = room, TrackSid = track.Sid, Muted = true }).WaitAsync(ct);
                    }
                    catch (Exception ex) when (IsNotFound(ex)) { } // ya la despublicó LiveKit
                }
            }
        }
        catch (Exception ex) when (IsNotFound(ex)) { }
    }

    public async Task<IReadOnlyList<string>> ListRoomsAsync(CancellationToken ct)
    {
        var response = await _client.ListRooms(new ListRoomsRequest()).WaitAsync(ct);
        // NumParticipants solo cuenta a quien ya tiene la conexión de medios activa: se listan todas.
        return [.. response.Rooms.Select(r => r.Name)];
    }
}
