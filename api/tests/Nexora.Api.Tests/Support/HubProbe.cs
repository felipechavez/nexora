using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Nexora.Api.Realtime;

namespace Nexora.Api.Tests.Support;

/// <summary>Cliente .NET de SignalR contra el servidor de prueba (WebSocket, JWT en la query). Guarda los eventos recibidos.</summary>
public sealed class HubProbe : IAsyncDisposable
{
    private readonly List<(string Name, JsonElement Payload)> _received = [];
    public HubConnection Connection { get; }

    private HubProbe(HubConnection connection) => Connection = connection;

    private static HubConnection Build(ApiFactory factory, string? token)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/chat"), o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                // Como un navegador: el JWT va en la query (el cliente .NET lo mandaría en una cabecera).
                o.WebSocketFactory = async (context, ct) =>
                {
                    var uri = token is null ? context.Uri : new Uri($"{context.Uri}&access_token={Uri.EscapeDataString(token)}");
                    return await factory.Server.CreateWebSocketClient().ConnectAsync(uri, ct);
                };
                if (token is not null) o.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        return connection;
    }

    /// <summary>Conecta y espera a «Ready»: a partir de ahí ya está en los grupos.</summary>
    public static Task<HubProbe> ConnectAsync(ApiFactory factory, Session session, bool waitReady = true) =>
        ConnectAsync(factory, session.AccessToken, waitReady);

    public static async Task<HubProbe> ConnectAsync(ApiFactory factory, string token, bool waitReady = true)
    {
        var probe = new HubProbe(Build(factory, token));
        foreach (var name in typeof(ChatEvents).GetFields().Select(f => (string)f.GetRawConstantValue()!))
        {
            var captured = name;
            probe.Connection.On<JsonElement>(captured, payload =>
            {
                lock (probe._received) probe._received.Add((captured, payload.Clone()));
            });
        }
        await probe.Connection.StartAsync();
        if (waitReady) await probe.WaitForAsync(ChatEvents.Ready);
        return probe;
    }

    /// <summary>Intenta conectar sin token (o con el indicado) y devuelve la excepción.</summary>
    public static async Task<Exception?> TryConnectAsync(ApiFactory factory, string? token)
    {
        await using var connection = Build(factory, token);
        try
        {
            await connection.StartAsync();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    public async Task<JsonElement> WaitForAsync(string name, Func<JsonElement, bool>? where = null, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            lock (_received)
            {
                foreach (var (n, payload) in _received)
                    if (n == name && (where is null || where(payload))) return payload;
            }
            await Task.Delay(25);
        }
        throw new TimeoutException($"No llegó el evento {name}.");
    }

    /// <summary>Comprueba que NO llega un evento en el tiempo indicado.</summary>
    public async Task AssertNoneAsync(string name, Func<JsonElement, bool>? where = null, int waitMs = 800)
    {
        await Task.Delay(waitMs);
        List<(string Name, JsonElement Payload)> copy;
        lock (_received) copy = [.. _received];
        await Assert.That(copy).DoesNotContain(e => e.Name == name && (where is null || where(e.Payload)));
    }

    public int Count(string name, Func<JsonElement, bool>? where = null)
    {
        lock (_received) return _received.Count(e => e.Name == name && (where is null || where(e.Payload)));
    }

    public ValueTask DisposeAsync() => Connection.DisposeAsync();
}
