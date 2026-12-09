using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using Nexora.Api.Common;
using StackExchange.Redis;

namespace Nexora.Api.Realtime;

/// <summary>
/// Estado compartido de las conexiones en Redis, válido con varias instancias de la API:
/// <list type="bullet">
/// <item><c>{prefix}:user-conns:{userId}</c>: conjunto ordenado connectionId → caducidad (ms). Es la presencia.</item>
/// <item><c>{prefix}:conn:{connectionId}</c>: connectionId → usuario, con TTL.</item>
/// <item><c>{prefix}:online</c>: usuarios cuyo «online» ya se difundió; sirve para difundir el «offline» de una
/// instancia caída, cuyas conexiones caducan sin que nadie las cierre.</item>
/// </list>
/// Cada instancia renueva con un latido las caducidades de SUS conexiones. Si la instancia cae, caducan solas.
/// </summary>
public sealed class RealtimeState(
    IConnectionMultiplexer redis, IOptions<RedisOptions> redisOptions, IOptions<PresenceOptions> presence, TimeProvider time)
{
    private readonly string _prefix = redisOptions.Value.Prefix;
    private readonly TimeSpan _ttl = TimeSpan.FromSeconds(presence.Value.ConnectionTtlSeconds);
    private readonly TimeSpan _typingInterval = TimeSpan.FromSeconds(presence.Value.TypingIntervalSeconds);
    private sealed record LocalConnection(Guid UserId, CancellationToken Aborted, Action? Abort, string? Stamp);

    private readonly ConcurrentDictionary<string, LocalConnection> _local = new();

    // Grupos de cada conexión de ESTA instancia. Es la fuente de verdad de la instancia: el latido recrea con ella
    // la anotación de Redis si se perdió (caída, reinicio o expiración).
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, byte>> _localGroups = new();

    private IDatabase Db => redis.GetDatabase();
    private string UserKey(Guid userId) => $"{_prefix}:user-conns:{userId:N}";
    private string ConnKey(string connectionId) => $"{_prefix}:conn:{connectionId}";
    private string OnlineKey => $"{_prefix}:online";
    private string LockKey => $"{_prefix}:reaper-lock";

    private long NowMs => time.GetUtcNow().ToUnixTimeMilliseconds();
    private long ExpiryMs => NowMs + (long)_ttl.TotalMilliseconds;

    private string GroupsKey(string connectionId) => $"{_prefix}:conn-groups:{connectionId}";

    /// <summary>Conexiones de ESTA instancia.</summary>
    public IReadOnlyList<KeyValuePair<string, Guid>> LocalConnections =>
        [.. _local.Select(c => KeyValuePair.Create(c.Key, c.Value.UserId))];

    public int LocalConnectionCount => _local.Count;

    /// <summary>Aborta las conexiones de ESTA instancia que cumplan el criterio (usuario, stamp). Devuelve cuántas.</summary>
    public int AbortLocalWhere(Func<Guid, string?, bool> predicate)
    {
        var aborted = 0;
        foreach (var (_, connection) in _local)
        {
            if (connection.Abort is null || connection.Aborted.IsCancellationRequested) continue;
            if (!predicate(connection.UserId, connection.Stamp)) continue;
            try { connection.Abort(); aborted++; }
            catch { /* la conexión ya se estaba cerrando */ }
        }
        return aborted;
    }

    /// <summary>Anota que la conexión está en el grupo del servidor (para poder reconciliar después).</summary>
    public async Task TrackGroupAsync(string connectionId, Guid serverId)
    {
        if (_local.ContainsKey(connectionId))
            _localGroups.GetOrAdd(connectionId, _ => new())[serverId] = 0;
        await Db.SetAddAsync(GroupsKey(connectionId), serverId.ToString("N"));
        await Db.KeyExpireAsync(GroupsKey(connectionId), _ttl * 2);
    }

    public Task UntrackGroupAsync(string connectionId, Guid serverId)
    {
        if (_localGroups.TryGetValue(connectionId, out var groups)) groups.TryRemove(serverId, out _);
        return Db.SetRemoveAsync(GroupsKey(connectionId), serverId.ToString("N"));
    }

    public async Task<HashSet<Guid>> GetTrackedGroupsAsync(string connectionId) =>
        (await Db.SetMembersAsync(GroupsKey(connectionId)))
            .Select(v => Guid.TryParseExact(v.ToString(), "N", out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty).ToHashSet();

    /// <summary>Registra la conexión. Devuelve true si el usuario pasa a estar online (hay que difundirlo).</summary>
    /// <param name="abort">Cierra la conexión (HubCallerContext.Abort).</param>
    /// <param name="stamp">Huella del SecurityStamp del JWT con que se abrió (claim «sst»).</param>
    public async Task<bool> RegisterAsync(
        string connectionId, Guid userId, CancellationToken aborted = default, Action? abort = null, string? stamp = null)
    {
        _local[connectionId] = new LocalConnection(userId, aborted, abort, stamp);
        var db = Db;
        await Task.WhenAll(
            db.SortedSetAddAsync(UserKey(userId), connectionId, ExpiryMs),
            db.KeyExpireAsync(UserKey(userId), _ttl * 2),
            db.StringSetAsync(ConnKey(connectionId), userId.ToString("N"), _ttl));
        return await db.SetAddAsync(OnlineKey, userId.ToString("N"));
    }

    /// <summary>Elimina la conexión. Devuelve true si el usuario se queda sin conexiones (pasa a offline).</summary>
    public async Task<bool> UnregisterAsync(string connectionId, Guid userId)
    {
        _local.TryRemove(connectionId, out _);
        _localGroups.TryRemove(connectionId, out _);
        var db = Db;
        await Task.WhenAll(
            db.SortedSetRemoveAsync(UserKey(userId), connectionId),
            db.KeyDeleteAsync(ConnKey(connectionId)),
            db.KeyDeleteAsync(GroupsKey(connectionId)));
        return await LiveCountAsync(userId) == 0 && await db.SetRemoveAsync(OnlineKey, userId.ToString("N"));
    }

    private async Task<long> LiveCountAsync(Guid userId) =>
        await Db.SortedSetLengthAsync(UserKey(userId), NowMs, double.PositiveInfinity);

    /// <summary>Conexiones vivas del usuario en cualquier instancia.</summary>
    public async Task<string[]> GetConnectionsAsync(Guid userId) =>
        (await Db.SortedSetRangeByScoreAsync(UserKey(userId), NowMs, double.PositiveInfinity))
            .Select(v => v.ToString()).ToArray();

    public async Task<HashSet<Guid>> GetOnlineAsync(IEnumerable<Guid> userIds)
    {
        var ids = userIds.Distinct().ToList();
        var counts = await Task.WhenAll(ids.Select(LiveCountAsync));
        return ids.Where((_, i) => counts[i] > 0).ToHashSet();
    }

    /// <summary>
    /// Olvida una conexión en Redis (presencia y grupos) sin tocar el estado local: se usa cuando no responde a una
    /// operación de grupo. Si en realidad está viva, el latido de su instancia la vuelve a registrar.
    /// </summary>
    public async Task ForgetConnectionAsync(string connectionId, Guid userId)
    {
        var db = Db;
        await Task.WhenAll(
            db.SortedSetRemoveAsync(UserKey(userId), connectionId),
            db.KeyDeleteAsync(ConnKey(connectionId)),
            db.KeyDeleteAsync(GroupsKey(connectionId)));
    }

    /// <summary>
    /// Da de baja las conexiones de esta instancia cuyo transporte ya murió sin pasar por OnDisconnectedAsync
    /// (si no, el latido las renovaría para siempre). Devuelve los usuarios que se quedan offline.
    /// </summary>
    public async Task<List<Guid>> SweepDeadAsync()
    {
        var wentOffline = new List<Guid>();
        foreach (var (connectionId, connection) in _local)
        {
            if (!connection.Aborted.IsCancellationRequested) continue;
            if (await UnregisterAsync(connectionId, connection.UserId)) wentOffline.Add(connection.UserId);
        }
        return wentOffline;
    }

    /// <summary>Renueva la caducidad de las conexiones de esta instancia.</summary>
    public async Task HeartbeatAsync()
    {
        var db = Db;
        var expiry = ExpiryMs;
        var tasks = new List<Task>();
        foreach (var (connectionId, local) in _local)
        {
            var userId = local.UserId;
            tasks.Add(db.SortedSetAddAsync(UserKey(userId), connectionId, expiry));
            tasks.Add(db.KeyExpireAsync(UserKey(userId), _ttl * 2));
            tasks.Add(db.StringSetAsync(ConnKey(connectionId), userId.ToString("N"), _ttl));
            // Recrea la anotación de grupos desde el estado local (SADD es idempotente).
            if (_localGroups.TryGetValue(connectionId, out var groups) && !groups.IsEmpty)
            {
                tasks.Add(db.SetAddAsync(GroupsKey(connectionId), groups.Keys.Select(g => (RedisValue)g.ToString("N")).ToArray()));
                tasks.Add(db.KeyExpireAsync(GroupsKey(connectionId), _ttl * 2));
            }
        }
        await Task.WhenAll(tasks);
    }

    /// <summary>
    /// Usuarios anunciados como online que ya no tienen ninguna conexión viva (instancia caída).
    /// Solo una instancia a la vez hace la limpieza. Devuelve los que pasan a offline.
    /// </summary>
    public async Task<List<Guid>> ReapAsync()
    {
        var wentOffline = new List<Guid>();
        if (!await Db.StringSetAsync(LockKey, "1", TimeSpan.FromMilliseconds(Math.Max(500, presence.Value.HeartbeatSeconds * 500)), When.NotExists)) return wentOffline;

        foreach (var member in await Db.SetMembersAsync(OnlineKey))
        {
            if (!Guid.TryParseExact(member.ToString(), "N", out var userId)) continue;
            if (await LiveCountAsync(userId) > 0) continue;
            await Db.SortedSetRemoveRangeByScoreAsync(UserKey(userId), double.NegativeInfinity, NowMs);
            if (await Db.SetRemoveAsync(OnlineKey, member)) wentOffline.Add(userId);
        }
        return wentOffline;
    }

    /// <summary>Tope de avisos por usuario y minuto (todos los canales). False si lo ha superado.</summary>
    public async Task<bool> TryConsumeTypingBudgetAsync(Guid userId)
    {
        var key = $"{_prefix}:typing-budget:{userId:N}";
        // Atómico: INCR + EXPIRE en dos pasos dejarían la clave sin caducidad si el segundo fallara. El script además
        // repone la caducidad si la clave la hubiera perdido.
        var count = (long)await Db.ScriptEvaluateAsync(
            "local c = redis.call('INCR', KEYS[1]) " +
            "if redis.call('PTTL', KEYS[1]) < 0 then redis.call('PEXPIRE', KEYS[1], ARGV[1]) end " +
            "return c",
            [key], [(long)TimeSpan.FromMinutes(1).TotalMilliseconds]);
        return count <= presence.Value.TypingUserLimitPerMinute;
    }

    /// <summary>Un aviso «escribiendo» por usuario y canal cada <c>TypingIntervalSeconds</c>. False si hay que descartarlo.</summary>
    public Task<bool> TryAcquireTypingSlotAsync(Guid userId, Guid channelId) =>
        Db.StringSetAsync($"{_prefix}:typing:{userId:N}:{channelId:N}", "1", _typingInterval, When.NotExists);
}
