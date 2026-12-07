using System.Collections.Concurrent;
using Nexora.Api.Voice;

namespace Nexora.Api.Tests.Support;

/// <summary>Doble de RoomService: guarda las llamadas, simula las salas y puede fallar a demanda.</summary>
public sealed class FakeLiveKitRooms : ILiveKitRooms
{
    public sealed record Call(string Op, string Room, string? Identity);

    private readonly ConcurrentQueue<Call> _calls = new();

    /// <summary>Salas simuladas: nombre de sala → participantes.</summary>
    public ConcurrentDictionary<string, List<LiveKitParticipant>> Rooms { get; } = new();

    /// <summary>Si es true, toda llamada falla (LiveKit caído).</summary>
    public volatile bool Fail;

    /// <summary>Retraso de cada llamada (para comprobar que ninguna petición espera sin tope).</summary>
    public volatile int DelayMs;

    public IReadOnlyList<Call> Calls => [.. _calls];

    public int Count(string op, string? room = null, string? identity = null) =>
        _calls.Count(c => c.Op == op && (room is null || c.Room == room) && (identity is null || c.Identity == identity));

    public void Add(string room, Guid userId, string sid = "PA_x", long joinedAtMs = 1000) =>
        Rooms.GetOrAdd(room, _ => []).Add(new LiveKitParticipant(userId.ToString(), sid, joinedAtMs));

    /// <summary>Simula que el participante publica (o deja de publicar, con null) una pista de pantalla compartida.</summary>
    public void SetScreenShare(string room, Guid userId, string? trackSid)
    {
        var list = Rooms[room];
        lock (list)
        {
            var i = list.FindIndex(p => p.Identity == userId.ToString());
            list[i] = list[i] with { ScreenTrackSid = trackSid };
        }
    }

    public void AddForeignIdentity(string room) =>
        Rooms.GetOrAdd(room, _ => []).Add(new LiveKitParticipant("identidad-ajena", "PA_x", 1));

    private async Task EnterAsync(string op, string room, string? identity, CancellationToken ct)
    {
        _calls.Enqueue(new Call(op, room, identity));
        if (DelayMs > 0) await Task.Delay(DelayMs, ct);
        if (Fail) throw new HttpRequestException("LiveKit no responde (simulado).");
    }

    public async Task RemoveParticipantAsync(string room, string identity, CancellationToken ct)
    {
        await EnterAsync("RemoveParticipant", room, identity, ct);
        if (Rooms.TryGetValue(room, out var list)) lock (list) list.RemoveAll(p => p.Identity == identity);
    }

    public async Task DeleteRoomAsync(string room, CancellationToken ct)
    {
        await EnterAsync("DeleteRoom", room, null, ct);
        Rooms.TryRemove(room, out _);
    }

    public async Task<IReadOnlyList<LiveKitParticipant>> ListParticipantsAsync(string room, CancellationToken ct)
    {
        await EnterAsync("ListParticipants", room, null, ct);
        if (!Rooms.TryGetValue(room, out var list)) return [];
        lock (list) return [.. list];
    }

    public async Task<IReadOnlyList<string>> ListRoomsAsync(CancellationToken ct)
    {
        await EnterAsync("ListRooms", "", null, ct);
        return [.. Rooms.Keys];
    }
}
