using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Nexora.Api.Common;
using StackExchange.Redis;

namespace Nexora.Api.Voice;

/// <summary><c>ServerMuted</c>: un moderador le ha silenciado el micrófono en este servidor (persistente: viene de la tabla VoiceMutes).</summary>
public sealed record VoiceParticipant(Guid UserId, string DisplayName, bool SelfMute, bool SelfDeaf, bool ScreenSharing, bool ServerMuted = false);

/// <summary>Estado de una sala. <c>Version</c> crece con cada cambio (y nunca retrocede, aunque Redis pierda la clave).</summary>
public sealed record VoiceApplyResult(bool Changed, long Version, IReadOnlyList<VoiceParticipant> Participants);

/// <summary>
/// Estado de voz en Redis, válido con varias instancias:
/// <list type="bullet">
/// <item><c>{prefix}:voice:room:{channelId}</c>: hash userId → JSON {n: nombre, m: selfMute, d: selfDeaf, j: entrada (ms), s: sid de LiveKit, h: transmite pantalla, t: sid de la pista de pantalla, v: silenciado por un moderador}.</item>
/// <item><c>{prefix}:voice:rooms</c>: canales con algún participante (los que reconcilia el servicio periódico).</item>
/// <item><c>{prefix}:voice:ver:{channelId}</c>: versión del estado del canal (milisegundos de Redis, o el anterior + 1).</item>
/// <item><c>{prefix}:voice:issued:{userId}</c>: canal del último token emitido al usuario (solo puede estar en uno).</item>
/// </list>
/// Cada cambio es un script Lua: la modificación, la versión y la lectura del estado resultante son atómicos, así
/// que dos instancias que difunden a la vez no pueden dejar a un cliente con un estado viejo (descarta versiones menores).
/// El sid de LiveKit identifica la sesión: un participant_left de una sesión anterior no borra a quien ya volvió a entrar.
/// </summary>
public sealed class VoiceState(IConnectionMultiplexer redis, IOptions<RedisOptions> redisOptions)
{
    private readonly string _prefix = redisOptions.Value.Prefix;
    private IDatabase Db => redis.GetDatabase();

    private string RoomKey(Guid channelId) => $"{_prefix}:voice:room:{channelId:N}";
    private string RoomsKey => $"{_prefix}:voice:rooms";
    private string VersionKey(Guid channelId) => $"{_prefix}:voice:ver:{channelId:N}";
    private string IssuedKey(Guid userId) => $"{_prefix}:voice:issued:{userId:N}";
    private string LockKey => $"{_prefix}:voice:reconcile-lock";

    private const string Script = """
        local op = ARGV[1]
        local field = ARGV[2]
        local existing = redis.call('HGET', KEYS[1], field)
        local changed = 0
        if op == 'join' then
          local doc = cjson.decode(ARGV[3])
          local replace = true
          if existing then
            local e = cjson.decode(existing)
            if e.s == doc.s then replace = false
            elseif (tonumber(e.j) or 0) > (tonumber(doc.j) or 0) then replace = false end
          end
          if replace then
            redis.call('HSET', KEYS[1], field, ARGV[3])
            redis.call('SADD', KEYS[2], ARGV[5])
            changed = 1
          end
        elseif op == 'leave' then
          if existing then
            local e = cjson.decode(existing)
            if ARGV[4] == '' or e.s == ARGV[4] then
              redis.call('HDEL', KEYS[1], field)
              changed = 1
              if redis.call('HLEN', KEYS[1]) == 0 then redis.call('SREM', KEYS[2], ARGV[5]) end
            end
          end
        elseif op == 'set' then
          if existing then
            local e = cjson.decode(existing)
            local m = ARGV[3] == '1'
            local d = ARGV[4] == '1'
            if e.m ~= m or e.d ~= d then
              e.m = m
              e.d = d
              redis.call('HSET', KEYS[1], field, cjson.encode(e))
              changed = 1
            end
          end
        elseif op == 'smute' then
          -- ARGV[3]: '1' silenciado por un moderador / '0' no. La BD manda: join lo trae de VoiceMutes.
          if existing then
            local e = cjson.decode(existing)
            local on = ARGV[3] == '1'
            if (e.v == true) ~= on then
              e.v = on
              redis.call('HSET', KEYS[1], field, cjson.encode(e))
              changed = 1
            end
          end
        elseif op == 'screen' then
          -- ARGV[3]: '1' empieza / '0' termina; ARGV[4]: sid de la sesión ('' = cualquiera); ARGV[6]: sid de la pista;
          -- ARGV[7]: '1' = fuerza (reconciliación: LiveKit es la verdad).
          if existing then
            local e = cjson.decode(existing)
            if ARGV[4] == '' or e.s == ARGV[4] then
              local on = ARGV[3] == '1'
              local track = ARGV[6]
              local cur = ''
              if type(e.t) == 'string' then cur = e.t end
              local stale = false
              -- Un unpublished de una pista anterior (llegado tarde) no apaga la pista nueva.
              if (not on) and ARGV[7] ~= '1' and track ~= '' and cur ~= '' and cur ~= track then stale = true end
              if not stale then
                local newT = ''
                if on then newT = track end
                if (e.h == true) ~= on or cur ~= newT then
                  e.h = on
                  e.t = newT
                  redis.call('HSET', KEYS[1], field, cjson.encode(e))
                  changed = 1
                end
              end
            end
          end
        elseif op == 'clear' then
          if redis.call('DEL', KEYS[1]) > 0 then changed = 1 end
          redis.call('SREM', KEYS[2], ARGV[5])
        end
        local version
        if changed == 1 then
          local t = redis.call('TIME')
          local ms = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
          local prev = tonumber(redis.call('GET', KEYS[3]) or '0')
          version = math.max(prev + 1, ms)
          redis.call('SET', KEYS[3], version, 'PX', 86400000)
        else
          version = tonumber(redis.call('GET', KEYS[3]) or '0')
        end
        return {changed, version, redis.call('HGETALL', KEYS[1])}
        """;

    private sealed record Doc(string N, bool M, bool D, long J, string S, bool H = false, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? T = null, bool V = false);

    private static readonly JsonSerializerOptions DocOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private async Task<VoiceApplyResult> ApplyAsync(
        string op, Guid channelId, Guid userId, string a3 = "", string a4 = "", string a6 = "", string a7 = "")
    {
        var result = await Db.ScriptEvaluateAsync(Script,
            [RoomKey(channelId), RoomsKey, VersionKey(channelId)],
            [op, userId.ToString("N"), a3, a4, channelId.ToString("N"), a6, a7]);
        var parts = (RedisResult[])result!;
        var flat = (RedisResult[])parts[2]!;
        var pairs = Enumerable.Range(0, flat.Length / 2).Select(i => KeyValuePair.Create((string)flat[2 * i]!, (string)flat[2 * i + 1]!));
        return new VoiceApplyResult((long)parts[0] == 1, (long)parts[1], Parse(pairs));
    }

    private static List<VoiceParticipant> Parse(IEnumerable<KeyValuePair<string, string>> entries)
    {
        var list = new List<(long Joined, VoiceParticipant Participant)>();
        foreach (var (field, value) in entries)
        {
            if (!Guid.TryParseExact(field, "N", out var userId)) continue;
            try
            {
                var doc = JsonSerializer.Deserialize<Doc>(value, DocOptions);
                if (doc is null) continue;
                list.Add((doc.J, new VoiceParticipant(userId, doc.N, doc.M, doc.D, doc.H, doc.V)));
            }
            catch (JsonException) { /* una entrada ilegible no debe romper el estado del canal */ }
        }
        return [.. list.OrderBy(x => x.Joined).ThenBy(x => x.Participant.UserId).Select(x => x.Participant)];
    }

    /// <summary><paramref name="serverMuted"/>: si el usuario tiene un silencio de servidor (tabla VoiceMutes), para que no se pierda al reconectar.</summary>
    public Task<VoiceApplyResult> JoinAsync(
        Guid channelId, Guid userId, string displayName, string sid, long joinedAtMs, bool serverMuted = false) =>
        ApplyAsync("join", channelId, userId,
            JsonSerializer.Serialize(new Doc(displayName, false, false, joinedAtMs, sid, V: serverMuted), DocOptions), sid);

    /// <summary>Refleja el silencio de servidor en el estado visible (solo si el usuario está en la sala).</summary>
    public Task<VoiceApplyResult> SetServerMutedAsync(Guid channelId, Guid userId, bool muted) =>
        ApplyAsync("smute", channelId, userId, muted ? "1" : "0");

    /// <summary>Quita al usuario. Con sid solo si es la misma sesión; sin sid, siempre.</summary>
    public Task<VoiceApplyResult> LeaveAsync(Guid channelId, Guid userId, string? sid) =>
        ApplyAsync("leave", channelId, userId, a4: sid ?? "");

    public Task<VoiceApplyResult> SetSelfAsync(Guid channelId, Guid userId, bool mute, bool deaf) =>
        ApplyAsync("set", channelId, userId, mute ? "1" : "0", deaf ? "1" : "0");

    /// <summary>
    /// Marca que el usuario empieza o deja de transmitir pantalla (webhooks track_published/track_unpublished). Solo si es la
    /// misma sesión (sid); un unpublished de una pista anterior no apaga la actual.
    /// </summary>
    public Task<VoiceApplyResult> SetScreenSharingAsync(Guid channelId, Guid userId, bool sharing, string? sid, string trackSid) =>
        ApplyAsync("screen", channelId, userId, sharing ? "1" : "0", sid ?? "", trackSid);

    /// <summary>Fija lo que dice LiveKit (reconciliación): sin comparar pistas.</summary>
    public Task<VoiceApplyResult> ForceScreenSharingAsync(Guid channelId, Guid userId, string sid, string? screenTrackSid) =>
        ApplyAsync("screen", channelId, userId, screenTrackSid is null ? "0" : "1", sid, screenTrackSid ?? "", "1");

    /// <summary>Borra el estado del canal (sala eliminada o terminada).</summary>
    public Task<VoiceApplyResult> ClearAsync(Guid channelId) => ApplyAsync("clear", channelId, Guid.Empty);

    public async Task<VoiceApplyResult> GetAsync(Guid channelId)
    {
        var db = Db;
        var all = await db.HashGetAllAsync(RoomKey(channelId));
        var version = (long?)await db.StringGetAsync(VersionKey(channelId)) ?? 0;
        return new VoiceApplyResult(false, version, Parse(all.Select(e => KeyValuePair.Create(e.Name.ToString(), e.Value.ToString()))));
    }

    public async Task<bool> IsInAsync(Guid channelId, Guid userId) =>
        await Db.HashExistsAsync(RoomKey(channelId), userId.ToString("N"));

    public async Task<long> CountAsync(Guid channelId) => await Db.HashLengthAsync(RoomKey(channelId));

    /// <summary>Canales con estado (algún participante).</summary>
    public async Task<List<Guid>> ActiveChannelsAsync() =>
        [.. (await Db.SetMembersAsync(RoomsKey))
            .Select(v => Guid.TryParseExact(v.ToString(), "N", out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)];

    /// <summary>
    /// Anota el canal del último token emitido y devuelve el anterior (null si no había). Sin caducidad: una clave
    /// que expirase con el usuario aún en la sala rompería la regla de un solo canal (una por usuario, a lo sumo).
    /// </summary>
    public async Task<Guid?> SwapIssuedAsync(Guid userId, Guid channelId)
    {
        var previous = await Db.StringSetAndGetAsync(IssuedKey(userId), channelId.ToString("N"));
        return Guid.TryParseExact(previous.ToString(), "N", out var id) ? id : null;
    }

    /// <summary>Canales con estado donde está el usuario. No depende de la clave «issued»: es la fuente de verdad de dónde está.</summary>
    public async Task<List<Guid>> ChannelsOfAsync(Guid userId)
    {
        var channels = await ActiveChannelsAsync();
        var inside = await Task.WhenAll(channels.Select(c => IsInAsync(c, userId)));
        return [.. channels.Where((_, i) => inside[i])];
    }

    public async Task<Guid?> GetIssuedAsync(Guid userId)
    {
        var value = await Db.StringGetAsync(IssuedKey(userId));
        return Guid.TryParseExact(value.ToString(), "N", out var id) ? id : null;
    }

    private string WebhookKey(string eventId) => $"{_prefix}:voice:wh:{eventId}";

    /// <summary>True si el webhook ya se procesó (reenvío o repetición de una petición firmada).</summary>
    public Task<bool> WebhookSeenAsync(string eventId) => Db.KeyExistsAsync(WebhookKey(eventId));

    public Task<bool> MarkWebhookAsync(string eventId) =>
        Db.StringSetAsync(WebhookKey(eventId), "1", TimeSpan.FromMinutes(15), When.NotExists);

    /// <summary>Un solo reconciliador a la vez entre instancias.</summary>
    public Task<bool> TryLockReconcileAsync(TimeSpan ttl) => Db.StringSetAsync(LockKey, "1", ttl, When.NotExists);
}
