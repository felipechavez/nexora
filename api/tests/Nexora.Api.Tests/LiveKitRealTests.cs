using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using DotNet.Testcontainers;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Livekit.Server.Sdk.Dotnet;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using DotNet.Testcontainers.Configurations;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

/// <summary>
/// Contra un LiveKit real (la misma imagen y versión que el compose). No hay un cliente WebRTC razonable en .NET:
/// el miembro entra por la señalización (WebSocket /rtc) con el token de la API, y un segundo participante WebRTC
/// real es el CLI oficial de LiveKit en un contenedor (comparte la red del servidor). El audio y la conexión del
/// navegador se verifican en las e2e del cliente web.
/// </summary>
public class LiveKitRealTests
{
    // Debe coincidir con infra/docker-compose.yml.
    private const string Image = "livekit/livekit-server:v1.9.0";

    // Cliente WebRTC real (pion) para tener un participante de verdad: el CLI oficial de LiveKit, fijado por digest.
    private const string CliImage = "livekit/livekit-cli@sha256:e11ef86b0f323180316da9f431ecbe34254eebb0177634f55bde1f4846e6cdff";

    private sealed record Captured(string Body, string Authorization);

    [Fact]
    public async Task Token_sala_webhook_firmado_listado_y_expulsion_contra_livekit_real()
    {
        await using var f = new ApiFactory { FakeRooms = null };
        await f.InitializeAsync();

        // Receptor de webhooks en el equipo de pruebas (Kestrel, solo loopback). El contenedor llega a él por el túnel de Testcontainers.
        var captured = new ConcurrentQueue<Captured>();
        var hook = WebApplication.CreateSlimBuilder();
        hook.WebHost.UseUrls("http://127.0.0.1:0");
        hook.Logging.ClearProviders();
        await using var receiver = hook.Build();
        receiver.MapPost("/hook", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body, Encoding.UTF8);
            captured.Enqueue(new Captured(await reader.ReadToEndAsync(), request.Headers.Authorization.ToString()));
            return Results.Ok();
        });
        await receiver.StartAsync();
        var hookPort = (ushort)new Uri(receiver.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        await TestcontainersSettings.ExposeHostPortsAsync(hookPort);

        var config = $"""
            port: 7880
            rtc:
              tcp_port: 7881
              use_external_ip: false
            webhook:
              api_key: {f.LiveKitKey}
              urls:
                - http://host.testcontainers.internal:{hookPort}/hook
            """;
        await using var livekit = new ContainerBuilder(Image)
            .WithEnvironment("LIVEKIT_KEYS", $"{f.LiveKitKey}: {f.LiveKitSecret}")
            .WithEnvironment("LIVEKIT_CONFIG", config)
            .WithPortBinding(7880, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(7880)))
            .Build();
        await livekit.StartAsync();
        var authority = $"{livekit.Hostname}:{livekit.GetMappedPublicPort(7880)}";
        f.Settings["LiveKit:Url"] = $"http://{authority}";
        f.Settings["LiveKit:PublicUrl"] = $"ws://{authority}";

        var w = await World.CreateAsync(f);
        var voice = await w.CreateChannelAsync();
        var room = $"voice-{voice.Id:N}";
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        var rooms = f.Services.GetRequiredService<ILiveKitRooms>();
        using var anonymous = f.CreateAnonymous();

        // 1. El token que emite la API vale en un LiveKit real: el miembro entra en la sala por la señalización.
        var token = await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>();
        Assert.Equal($"ws://{authority}", token.Url);
        Assert.Equal(room, token.Room);
        using var memberSocket = await JoinSignalAsync(token);

        // 2. Webhook firmado por LiveKit (room_started, creado al entrar el miembro): la API lo acepta; manipulado, lo rechaza.
        var started = await WaitHookAsync(captured, "room_started");
        using (var tampered = await anonymous.SendAsync(WebhookRequest(started.Body.Replace(room, "voice-" + Guid.NewGuid().ToString("N")), started.Authorization)))
            Assert.Equal(HttpStatusCode.Unauthorized, tampered.StatusCode);
        using (var valid = await anonymous.SendAsync(WebhookRequest(started.Body, started.Authorization)))
            Assert.Equal(HttpStatusCode.OK, valid.StatusCode);

        // 3. Un participante WebRTC real (CLI de LiveKit, mismo espacio de red que el servidor) entra como el admin.
        await using var client = new ContainerBuilder(CliImage)
            .WithCreateParameterModifier(p =>
            {
                p.HostConfig!.NetworkMode = $"container:{livekit.Id}";
                p.HostConfig.ExtraHosts = []; // incompatible con compartir la red de otro contenedor
            })
            .WithCommand("room", "join", "--url", "ws://127.0.0.1:7880", "--api-key", f.LiveKitKey, "--api-secret", f.LiveKitSecret,
                "--identity", w.Admin.UserId.ToString(), room)
            .Build();
        await client.StartAsync();

        // 4. participant_joined firmado por LiveKit → estado de voz → VoiceStateChanged para todos.
        var joined = await WaitHookAsync(captured, "participant_joined", w.Admin.UserId.ToString());
        using (var response = await anonymous.SendAsync(WebhookRequest(joined.Body, joined.Authorization)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Admin"));

        // 5. RoomService real: ListRooms y ListParticipants; la reconciliación recoge a quien no tuvo webhook (el miembro, solo señalización).
        Assert.Contains(room, await rooms.ListRoomsAsync(default));
        Assert.Equal(
            new[] { w.Admin.UserId.ToString(), w.Member.UserId.ToString() }.Order(),
            (await rooms.ListParticipantsAsync(room, default)).Select(p => p.Identity).Order());
        Assert.True(await f.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default) > 0);
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro", "Admin"));

        // 6. Expulsar al admin: RemoveParticipant corta la conexión ya establecida y LiveKit avisa con participant_left.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Delete($"{w.Base}/members/{w.Admin.UserId}")).StatusCode);
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));
        var left = await WaitHookAsync(captured, "participant_left", w.Admin.UserId.ToString());
        using (var response = await anonymous.SendAsync(WebhookRequest(left.Body, left.Authorization)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(w.Member.UserId.ToString(), Assert.Single(await rooms.ListParticipantsAsync(room, default)).Identity);

        // 7. Y al miembro: su WebSocket (conexión ya establecida con un token aún vigente) se cierra.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode);
        await ExpectClosedAsync(memberSocket);
        Assert.Empty(await rooms.ListParticipantsAsync(room, default));

        // 8. Idempotencia contra el servidor real: sacar a quien no está o borrar una sala inexistente no es un error.
        await rooms.RemoveParticipantAsync(room, w.Member.UserId.ToString(), default);
        await rooms.RemoveParticipantAsync($"voice-{Guid.NewGuid():N}", w.Member.UserId.ToString(), default);
        await rooms.DeleteRoomAsync($"voice-{Guid.NewGuid():N}", default);
        Assert.Empty(await rooms.ListParticipantsAsync($"voice-{Guid.NewGuid():N}", default));

        // 9. Borrar el canal borra la sala real y desconecta a quien siga dentro.
        var ownerToken = await (await w.Owner.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>();
        using var ownerSocket = await JoinSignalAsync(ownerToken);
        Assert.Single(await rooms.ListParticipantsAsync(room, default));
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Delete($"{w.Base}/channels/{voice.Id}")).StatusCode);
        await ExpectClosedAsync(ownerSocket);
        Assert.DoesNotContain(room, await rooms.ListRoomsAsync(default));
    }

    private static async Task<ClientWebSocket> JoinSignalAsync(VoiceToken token)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(
            new Uri($"{token.Url}/rtc?access_token={Uri.EscapeDataString(token.Token)}&auto_subscribe=1&sdk=js&version=2.0.0&protocol=15"), default);
        Assert.NotEmpty(await ReceiveAsync(socket)); // JoinResponse (protobuf): LiveKit aceptó el token
        return socket;
    }

    private static async Task<byte[]> ReceiveAsync(ClientWebSocket socket)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var buffer = new byte[16 * 1024];
        var result = await socket.ReceiveAsync(buffer, cts.Token);
        return buffer[..result.Count];
    }

    private static async Task ExpectClosedAsync(ClientWebSocket socket)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var buffer = new byte[16 * 1024];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(buffer, cts.Token);
                if (result.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch (WebSocketException) { /* cierre sin handshake: también es una desconexión */ }
        Assert.NotEqual(WebSocketState.Open, socket.State);
    }

    private static async Task<Captured> WaitHookAsync(ConcurrentQueue<Captured> queue, string name, string? containing = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            var found = queue.FirstOrDefault(c => c.Body.Contains($"\"event\":\"{name}\"") && (containing is null || c.Body.Contains(containing)));
            if (found is not null) return found;
            await Task.Delay(100);
        }
        throw new TimeoutException($"LiveKit no envió el webhook {name}. Recibidos: {string.Join(", ", queue.Select(c => c.Body[..Math.Min(40, c.Body.Length)]))}");
    }
}
