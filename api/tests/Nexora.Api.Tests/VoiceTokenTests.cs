using System.Net;
using System.Text.Json;
using Livekit.Server.Sdk.Dotnet;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using TUnit.Assertions.Enums;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(VoiceTokenTests))]
[ParallelGroup(Tandas.T2)]
public class VoiceTokenTests(ApiFactory factory)
{
    [Test]
    public async Task Un_miembro_recibe_un_token_con_los_permisos_exactos()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();

        var response = await w.Member.Post(TokenUrl(w, voice.Id));
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var body = await response.ReadAsync<VoiceToken>();

        var expectedRoom = $"voice-{voice.Id:N}";
        await Assert.That(body.Room).IsEqualTo(expectedRoom);
        await Assert.That(body.Url).IsEqualTo("ws://localhost:7880"); // la pública, no la interna
        await Assert.That(await response.Content.ReadAsStringAsync()).DoesNotContain(factory.LiveKitSecret);

        // La firma es válida con la clave de la API y el token dice lo que debe decir.
        var claims = new TokenVerifier(factory.LiveKitKey, factory.LiveKitSecret).Verify(body.Token);
        await Assert.That(claims.Identity).IsEqualTo(w.Member.UserId.ToString());

        var payload = Payload(body.Token);
        await Assert.That(payload.GetProperty("iss").GetString()).IsEqualTo(factory.LiveKitKey);
        await Assert.That(payload.GetProperty("sub").GetString()).IsEqualTo(w.Member.UserId.ToString());
        await Assert.That(payload.GetProperty("name").GetString()).IsEqualTo("Miembro");
        var lifetime = payload.GetProperty("exp").GetInt64() - payload.GetProperty("nbf").GetInt64();
        await Assert.That(lifetime).IsBetween(9 * 60, 11 * 60);

        var video = payload.GetProperty("video");
        await Assert.That(video.GetProperty("room").GetString()).IsEqualTo(expectedRoom);
        await Assert.That(video.GetProperty("roomJoin").GetBoolean()).IsTrue();
        await Assert.That(video.GetProperty("canSubscribe").GetBoolean()).IsTrue();
        await Assert.That(video.GetProperty("canPublish").GetBoolean()).IsTrue();
        await Assert.That(video.GetProperty("canPublishSources").EnumerateArray().Select(x => x.GetString()!).ToArray()).IsEquivalentTo(new[] { "microphone", "screen_share", "screen_share_audio" }, CollectionOrdering.Matching);
        await Assert.That(video.GetProperty("canPublishSources").EnumerateArray().Select(x => x.GetString())).DoesNotContain("camera");
        await Assert.That(video.GetProperty("canPublishData").GetBoolean()).IsFalse();
        await Assert.That(video.GetProperty("canUpdateOwnMetadata").GetBoolean()).IsFalse();
        // Ningún permiso de administración.
        foreach (var admin in new[] { "roomAdmin", "roomCreate", "roomList", "roomRecord", "ingressAdmin", "hidden", "recorder", "agent" })
            await Assert.That(video.TryGetProperty(admin, out var value) && value.ValueKind == JsonValueKind.True).IsFalse().Because(admin);
        // El máximo de la sala lo aplica LiveKit al crearla.
        await Assert.That(payload.GetProperty("roomConfig").GetProperty("maxParticipants").GetInt32()).IsEqualTo(25);
    }

    [Test]
    public async Task Solo_los_miembros_y_solo_en_canales_de_voz()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var other = await World.CreateAsync(factory);
        var foreignVoice = await other.CreateChannelAsync();

        await Assert.That((await w.Outsider.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.NotFound); // no miembro
        await Assert.That((await w.Member.Post(TokenUrl(w, w.GeneralChannelId))).StatusCode).IsEqualTo(HttpStatusCode.BadRequest); // texto
        await Assert.That((await w.Member.Post(TokenUrl(w, Guid.NewGuid()))).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        // Un canal de otro servidor es inaccesible aunque el usuario sea miembro de este.
        await Assert.That((await w.Member.Post(TokenUrl(w, foreignVoice.Id))).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await factory.CreateAnonymous().PostAsync(TokenUrl(w, voice.Id), null)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

        var problem = await (await w.Outsider.Post(TokenUrl(w, voice.Id))).Content.ReadAsStringAsync();
        await Assert.That(problem).Contains("\"status\":404");
    }

    [Test]
    public async Task Limita_las_peticiones_por_usuario()
    {
        await using var limited = new ApiFactory();
        await limited.InitializeAsync();
        limited.Settings["RateLimiting:Enabled"] = "true";
        limited.Settings["RateLimiting:AuthPermitLimit"] = "1000";
        limited.Settings["RateLimiting:VoicePermitLimit"] = "2";
        limited.Settings["RateLimiting:VoiceWindowSeconds"] = "60";
        var w = await World.CreateAsync(limited);
        var voice = await w.CreateChannelAsync();

        await Assert.That((await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That((await w.Admin.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK); // otro usuario
    }

    [Test]
    public async Task Una_sala_llena_no_emite_token_salvo_a_quien_ya_esta_dentro()
    {
        await using var small = new ApiFactory();
        await small.InitializeAsync();
        small.Settings["LiveKit:MaxParticipantsPerRoom"] = "1";
        var w = await World.CreateAsync(small);
        var voice = await w.CreateChannelAsync();

        await Assert.That((await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await PostWebhookAsync(small, Joined(voice.Id, w.Member.UserId))).IsEqualTo(HttpStatusCode.OK);

        await Assert.That((await w.Admin.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That((await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK); // reconectar
        var payload = Payload((await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>()).Token);
        await Assert.That(payload.GetProperty("roomConfig").GetProperty("maxParticipants").GetInt32()).IsEqualTo(1);
    }

    [Test]
    public async Task Pedir_el_token_de_otro_canal_saca_al_usuario_del_anterior()
    {
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        var w = await World.CreateAsync(f);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");

        await Assert.That((await w.Member.Post(TokenUrl(w, a.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(f.FakeRooms!.Count("RemoveParticipant")).IsEqualTo(0); // la primera vez no hay nada que quitar
        await Assert.That((await w.Member.Post(TokenUrl(w, a.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK); // el mismo canal tampoco
        await Assert.That(f.FakeRooms.Count("RemoveParticipant")).IsEqualTo(0);

        await Assert.That((await w.Member.Post(TokenUrl(w, b.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(f.FakeRooms.Count("RemoveParticipant", $"voice-{a.Id:N}", w.Member.UserId.ToString())).IsEqualTo(1);
        await Assert.That(await f.WithDbAsync(db => db.VoiceCleanups.CountAsync())).IsEqualTo(0); // resuelto: nada pendiente
    }

    [Test]
    public async Task Si_la_clave_del_ultimo_token_se_pierde_se_saca_igualmente_de_la_sala_anterior()
    {
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        var w = await World.CreateAsync(f);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");
        await w.Member.Post(TokenUrl(w, a.Id));
        await PostWebhookAsync(f, Joined(a.Id, w.Member.UserId)); // lleva un buen rato en A

        // La clave del último token caduca (o Redis la pierde).
        var db = f.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        await Assert.That(await db.KeyDeleteAsync($"{f.Settings["Redis:Prefix"]}:voice:issued:{w.Member.UserId:N}")).IsTrue();
        await Assert.That((await db.KeyTimeToLiveAsync($"{f.Settings["Redis:Prefix"]}:voice:issued:{w.Member.UserId:N}"))).IsNull();

        await Assert.That((await w.Member.Post(TokenUrl(w, b.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(f.FakeRooms!.Count("RemoveParticipant", $"voice-{a.Id:N}", w.Member.UserId.ToString())).IsEqualTo(1);
        // Y la clave nueva no caduca mientras el usuario siga en la sala.
        await Assert.That(await db.KeyTimeToLiveAsync($"{f.Settings["Redis:Prefix"]}:voice:issued:{w.Member.UserId:N}")).IsNull();
    }

    [Test]
    public async Task El_cambio_de_silencio_tiene_su_propio_limite_aparte_del_del_token()
    {
        await using var limited = new ApiFactory();
        await limited.InitializeAsync();
        limited.Settings["RateLimiting:Enabled"] = "true";
        limited.Settings["RateLimiting:AuthPermitLimit"] = "1000";
        limited.Settings["RateLimiting:VoicePermitLimit"] = "1";
        limited.Settings["RateLimiting:VoiceStatePermitLimit"] = "3";
        var w = await World.CreateAsync(limited);
        var voice = await w.CreateChannelAsync();
        await Assert.That((await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await PostWebhookAsync(limited, Joined(voice.Id, w.Member.UserId));

        for (var i = 0; i < 3; i++)
            await Assert.That((await w.Member.Put($"{w.Base}/voice/me", new { selfMute = i % 2 == 0, selfDeaf = false })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Member.Put($"{w.Base}/voice/me", new { selfMute = false, selfDeaf = false })).StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That((await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests); // el del token, el suyo
    }

    [Test]
    public async Task Si_livekit_falla_al_cambiar_de_canal_la_salida_queda_pendiente_y_se_reintenta()
    {
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        var w = await World.CreateAsync(f);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");
        await w.Member.Post(TokenUrl(w, a.Id));

        f.FakeRooms!.Fail = true;
        await Assert.That((await w.Member.Post(TokenUrl(w, b.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK); // el token se emite igualmente
        await Assert.That(await f.WithDbAsync(db => db.VoiceCleanups.CountAsync())).IsEqualTo(1);

        f.FakeRooms.Fail = false;
        await f.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        await Assert.That(await f.WithDbAsync(db => db.VoiceCleanups.CountAsync())).IsEqualTo(0);
        await Assert.That(f.FakeRooms.Count("RemoveParticipant", $"voice-{a.Id:N}", w.Member.UserId.ToString()) >= 2).IsTrue();
    }

    [Test]
    public async Task No_registra_tokens_ni_nombres_en_los_logs()
    {
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        var w = await World.CreateAsync(f);
        var voice = await w.CreateChannelAsync();
        var token = (await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>()).Token;
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));
        await f.CreateAnonymous().SendAsync(WebhookRequest("{\"secreto\":\"valor-privado\"}", "firma-falsa"));

        var logs = string.Join('\n', f.Logs);
        await Assert.That(logs).DoesNotContain(token);
        await Assert.That(logs).DoesNotContain("valor-privado");
        await Assert.That(logs).DoesNotContain("firma-falsa");
        await Assert.That(logs).DoesNotContain(f.LiveKitSecret);
        await Assert.That(logs).DoesNotContain("Miembro");
    }
}
