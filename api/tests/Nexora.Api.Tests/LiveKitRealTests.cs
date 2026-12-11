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
using TUnit.Assertions.Enums;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

/// <summary>
/// Contra un LiveKit real (la misma imagen y versión que el compose). No hay un cliente WebRTC razonable en .NET:
/// el miembro entra por la señalización (WebSocket /rtc) con el token de la API, y un segundo participante WebRTC
/// real es el CLI oficial de LiveKit en un contenedor (comparte la red del servidor). El audio y la conexión del
/// navegador se verifican en las e2e del cliente web.
/// </summary>
[NotInParallel(nameof(LiveKitRealTests))]
public class LiveKitRealTests
{
    // Debe coincidir con infra/docker-compose.yml.
    private const string Image = "livekit/livekit-server:v1.13.11@sha256:25cd902de7cacbd5f1f779f6a6ac1eae20ba8f56b0935934ce6b0ab80d1e3d20";

    // Cliente WebRTC real (pion) para tener un participante de verdad: el CLI oficial de LiveKit, fijado por digest.
    private const string CliImage = "livekit/livekit-cli@sha256:e11ef86b0f323180316da9f431ecbe34254eebb0177634f55bde1f4846e6cdff";

    private sealed record Captured(string Body, string Authorization);

    [Test]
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
        await Assert.That(token.Url).IsEqualTo($"ws://{authority}");
        await Assert.That(token.Room).IsEqualTo(room);
        using var memberSocket = await JoinSignalAsync(token);

        // 2. Webhook firmado por LiveKit (room_started, creado al entrar el miembro): la API lo acepta; manipulado, lo rechaza.
        var started = await WaitHookAsync(captured, "room_started");
        using (var tampered = await anonymous.SendAsync(WebhookRequest(started.Body.Replace(room, "voice-" + Guid.NewGuid().ToString("N")), started.Authorization)))
            await Assert.That(tampered.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        using (var valid = await anonymous.SendAsync(WebhookRequest(started.Body, started.Authorization)))
            await Assert.That(valid.StatusCode).IsEqualTo(HttpStatusCode.OK);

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
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Admin"));

        // 5. RoomService real: ListRooms y ListParticipants; la reconciliación recoge a quien no tuvo webhook (el miembro, solo señalización).
        await Assert.That(await rooms.ListRoomsAsync(default)).Contains(room);
        await Assert.That((await rooms.ListParticipantsAsync(room, default)).Select(p => p.Identity).Order()).IsEquivalentTo(new[] { w.Admin.UserId.ToString(), w.Member.UserId.ToString() }.Order(), CollectionOrdering.Matching);
        await Assert.That(await f.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default) > 0).IsTrue();
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro", "Admin"));

        // 6. Expulsar al admin: RemoveParticipant corta la conexión ya establecida y LiveKit avisa con participant_left.
        await Assert.That((await w.Owner.Delete($"{w.Base}/members/{w.Admin.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));
        var left = await WaitHookAsync(captured, "participant_left", w.Admin.UserId.ToString());
        using (var response = await anonymous.SendAsync(WebhookRequest(left.Body, left.Authorization)))
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var remaining = await Assert.That(await rooms.ListParticipantsAsync(room, default)).HasSingleItem();
        await Assert.That(remaining.Identity).IsEqualTo(w.Member.UserId.ToString());

        // 7. Y al miembro: su WebSocket (conexión ya establecida con un token aún vigente) se cierra.
        await Assert.That((await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await ExpectClosedAsync(memberSocket);
        await Assert.That(await rooms.ListParticipantsAsync(room, default)).IsEmpty();

        // 8. Idempotencia contra el servidor real: sacar a quien no está o borrar una sala inexistente no es un error.
        await rooms.RemoveParticipantAsync(room, w.Member.UserId.ToString(), default);
        await rooms.RemoveParticipantAsync($"voice-{Guid.NewGuid():N}", w.Member.UserId.ToString(), default);
        await rooms.DeleteRoomAsync($"voice-{Guid.NewGuid():N}", default);
        await Assert.That(await rooms.ListParticipantsAsync($"voice-{Guid.NewGuid():N}", default)).IsEmpty();

        // 9. Borrar el canal borra la sala real y desconecta a quien siga dentro.
        var ownerToken = await (await w.Owner.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>();
        using var ownerSocket = await JoinSignalAsync(ownerToken);
        await Assert.That(await rooms.ListParticipantsAsync(room, default)).HasSingleItem();
        await Assert.That((await w.Owner.Delete($"{w.Base}/channels/{voice.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await ExpectClosedAsync(ownerSocket);
        await Assert.That(await rooms.ListRoomsAsync(default)).DoesNotContain(room);
    }

    /// <summary>
    /// Moderación de voz contra un LiveKit real: UpdateParticipant quita (y devuelve) el permiso de micrófono y de pantalla de
    /// quien ya está conectado, sin tocar el resto de sus permisos, su nombre ni su conexión.
    /// </summary>
    [Test]
    public async Task Silenciar_y_cortar_pantalla_cambian_los_permisos_en_vivo_contra_livekit_real()
    {
        await using var f = new ApiFactory { FakeRooms = null };
        await f.InitializeAsync();
        var config = """
            port: 7880
            rtc:
              tcp_port: 7881
              use_external_ip: false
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
        var id = w.Member.UserId.ToString();
        var rooms = f.Services.GetRequiredService<ILiveKitRooms>();
        var raw = new RoomServiceClient($"http://{authority}", f.LiveKitKey, f.LiveKitSecret);

        async Task<(string[] Sources, string Name, bool CanPublish)> PermissionsAsync()
        {
            var info = await raw.GetParticipant(new RoomParticipantIdentity { Room = room, Identity = id });
            return ([.. info.Permission.CanPublishSources.Select(s => s.ToString())], info.Name, info.Permission.CanPublish);
        }

        var token = await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>();
        using var socket = await JoinSignalAsync(token);
        var before = await PermissionsAsync();
        await Assert.That(before.Sources).IsEquivalentTo(["Microphone", "ScreenShare", "ScreenShareAudio"], CollectionOrdering.Matching);
        await Assert.That(before.Name).IsEqualTo("Miembro");
        var initial = await Assert.That(await rooms.ListParticipantsAsync(room, default)).HasSingleItem();
        await Assert.That(initial.MicrophoneAllowed).IsTrue();

        // La reconciliación puebla el estado visible (aquí no hay webhooks): sin él no se sabe en qué sala está.
        await f.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);

        // Silencio de servidor: LiveKit acepta la llamada y el permiso cambia en vivo; la conexión y el resto siguen igual.
        await Assert.That((await w.Admin.Put($"{w.Base}/voice/mutes/{w.Member.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        var muted = await PermissionsAsync();
        await Assert.That(muted.Sources).IsEquivalentTo(["ScreenShare", "ScreenShareAudio"], CollectionOrdering.Matching);
        await Assert.That(muted.CanPublish).IsTrue();
        await Assert.That(muted.Name).IsEqualTo("Miembro");
        var whileMuted = await Assert.That(await rooms.ListParticipantsAsync(room, default)).HasSingleItem();
        await Assert.That(whileMuted.MicrophoneAllowed).IsFalse();
        await Assert.That(socket.State).IsEqualTo(WebSocketState.Open);

        // Cortar pantalla: quita pantalla y su audio, y respeta el silencio ya aplicado.
        await Assert.That((await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/stop-screen")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        var stopped = await PermissionsAsync(); // sin ninguna fuente permitida: CanPublish a false (lista vacía = todas en LiveKit)
        await Assert.That(stopped.CanPublish).IsFalse();
        var afterStop = await Assert.That(await rooms.ListParticipantsAsync(room, default)).HasSingleItem();
        await Assert.That(afterStop.MicrophoneAllowed).IsFalse();

        // Quitar el silencio devuelve solo el micrófono (la pantalla sigue cortada hasta pedir otro token).
        await Assert.That((await w.Admin.Delete($"{w.Base}/voice/mutes/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        var restored = await PermissionsAsync();
        await Assert.That(restored.Sources).IsEquivalentTo(["Microphone"], CollectionOrdering.Matching);
        await Assert.That(restored.CanPublish).IsTrue();
        var afterRestore = await Assert.That(await rooms.ListParticipantsAsync(room, default)).HasSingleItem();
        await Assert.That(afterRestore.MicrophoneAllowed).IsTrue();

        // Idempotencia: quien no está en la sala no es un error.
        await rooms.SetPublishPermissionsAsync(room, Guid.NewGuid().ToString(), false, false, default);
        await rooms.SetPublishPermissionsAsync($"voice-{Guid.NewGuid():N}", id, false, false, default);

        // Desconectar: RemoveParticipant por la outbox cierra la conexión real.
        await Assert.That((await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/disconnect")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await ExpectClosedAsync(socket);
        await Assert.That(await rooms.ListParticipantsAsync(room, default)).IsEmpty();
    }

    private static async Task<ClientWebSocket> JoinSignalAsync(VoiceToken token)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(
            new Uri($"{token.Url}/rtc?access_token={Uri.EscapeDataString(token.Token)}&auto_subscribe=1&sdk=js&version=2.0.0&protocol=15"), default);
        await Assert.That(await ReceiveAsync(socket)).IsNotEmpty(); // JoinResponse (protobuf): LiveKit aceptó el token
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
        await Assert.That(socket.State).IsNotEqualTo(WebSocketState.Open);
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
