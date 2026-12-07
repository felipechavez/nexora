using System.Net;
using System.Text.Json;
using Livekit.Server.Sdk.Dotnet;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

public class VoiceTokenTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Un_miembro_recibe_un_token_con_los_permisos_exactos()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();

        var response = await w.Member.Post(TokenUrl(w, voice.Id));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.ReadAsync<VoiceToken>();

        var expectedRoom = $"voice-{voice.Id:N}";
        Assert.Equal(expectedRoom, body.Room);
        Assert.Equal("ws://localhost:7880", body.Url); // la pública, no la interna
        Assert.DoesNotContain(factory.LiveKitSecret, await response.Content.ReadAsStringAsync());

        // La firma es válida con la clave de la API y el token dice lo que debe decir.
        var claims = new TokenVerifier(factory.LiveKitKey, factory.LiveKitSecret).Verify(body.Token);
        Assert.Equal(w.Member.UserId.ToString(), claims.Identity);

        var payload = Payload(body.Token);
        Assert.Equal(factory.LiveKitKey, payload.GetProperty("iss").GetString());
        Assert.Equal(w.Member.UserId.ToString(), payload.GetProperty("sub").GetString());
        Assert.Equal("Miembro", payload.GetProperty("name").GetString());
        var lifetime = payload.GetProperty("exp").GetInt64() - payload.GetProperty("nbf").GetInt64();
        Assert.InRange(lifetime, 9 * 60, 11 * 60);

        var video = payload.GetProperty("video");
        Assert.Equal(expectedRoom, video.GetProperty("room").GetString());
        Assert.True(video.GetProperty("roomJoin").GetBoolean());
        Assert.True(video.GetProperty("canSubscribe").GetBoolean());
        Assert.True(video.GetProperty("canPublish").GetBoolean());
        Assert.Equal(new[] { "microphone", "screen_share", "screen_share_audio" }, video.GetProperty("canPublishSources").EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.DoesNotContain("camera", video.GetProperty("canPublishSources").EnumerateArray().Select(x => x.GetString()));
        Assert.False(video.GetProperty("canPublishData").GetBoolean());
        Assert.False(video.GetProperty("canUpdateOwnMetadata").GetBoolean());
        // Ningún permiso de administración.
        foreach (var admin in new[] { "roomAdmin", "roomCreate", "roomList", "roomRecord", "ingressAdmin", "hidden", "recorder", "agent" })
            Assert.False(video.TryGetProperty(admin, out var value) && value.ValueKind == JsonValueKind.True, admin);
        // El máximo de la sala lo aplica LiveKit al crearla.
        Assert.Equal(25, payload.GetProperty("roomConfig").GetProperty("maxParticipants").GetInt32());
    }

    [Fact]
    public async Task Solo_los_miembros_y_solo_en_canales_de_voz()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var other = await World.CreateAsync(factory);
        var foreignVoice = await other.CreateChannelAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await w.Outsider.Post(TokenUrl(w, voice.Id))).StatusCode); // no miembro
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Member.Post(TokenUrl(w, w.GeneralChannelId))).StatusCode); // texto
        Assert.Equal(HttpStatusCode.NotFound, (await w.Member.Post(TokenUrl(w, Guid.NewGuid()))).StatusCode);
        // Un canal de otro servidor es inaccesible aunque el usuario sea miembro de este.
        Assert.Equal(HttpStatusCode.NotFound, (await w.Member.Post(TokenUrl(w, foreignVoice.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateAnonymous().PostAsync(TokenUrl(w, voice.Id), null)).StatusCode);

        var problem = await (await w.Outsider.Post(TokenUrl(w, voice.Id))).Content.ReadAsStringAsync();
        Assert.Contains("\"status\":404", problem);
    }

    [Fact]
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

        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Admin.Post(TokenUrl(w, voice.Id))).StatusCode); // otro usuario
    }

    [Fact]
    public async Task Una_sala_llena_no_emite_token_salvo_a_quien_ya_esta_dentro()
    {
        await using var small = new ApiFactory();
        await small.InitializeAsync();
        small.Settings["LiveKit:MaxParticipantsPerRoom"] = "1";
        var w = await World.CreateAsync(small);
        var voice = await w.CreateChannelAsync();

        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(small, Joined(voice.Id, w.Member.UserId)));

        Assert.Equal(HttpStatusCode.Conflict, (await w.Admin.Post(TokenUrl(w, voice.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode); // reconectar
        var payload = Payload((await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>()).Token);
        Assert.Equal(1, payload.GetProperty("roomConfig").GetProperty("maxParticipants").GetInt32());
    }

    [Fact]
    public async Task Pedir_el_token_de_otro_canal_saca_al_usuario_del_anterior()
    {
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        var w = await World.CreateAsync(f);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");

        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, a.Id))).StatusCode);
        Assert.Equal(0, f.FakeRooms!.Count("RemoveParticipant")); // la primera vez no hay nada que quitar
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, a.Id))).StatusCode); // el mismo canal tampoco
        Assert.Equal(0, f.FakeRooms.Count("RemoveParticipant"));

        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, b.Id))).StatusCode);
        Assert.Equal(1, f.FakeRooms.Count("RemoveParticipant", $"voice-{a.Id:N}", w.Member.UserId.ToString()));
        Assert.Equal(0, await f.WithDbAsync(db => db.VoiceCleanups.CountAsync())); // resuelto: nada pendiente
    }

    [Fact]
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
        Assert.True(await db.KeyDeleteAsync($"{f.Settings["Redis:Prefix"]}:voice:issued:{w.Member.UserId:N}"));
        Assert.Null((await db.KeyTimeToLiveAsync($"{f.Settings["Redis:Prefix"]}:voice:issued:{w.Member.UserId:N}")));

        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, b.Id))).StatusCode);
        Assert.Equal(1, f.FakeRooms!.Count("RemoveParticipant", $"voice-{a.Id:N}", w.Member.UserId.ToString()));
        // Y la clave nueva no caduca mientras el usuario siga en la sala.
        Assert.Null(await db.KeyTimeToLiveAsync($"{f.Settings["Redis:Prefix"]}:voice:issued:{w.Member.UserId:N}"));
    }

    [Fact]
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
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode);
        await PostWebhookAsync(limited, Joined(voice.Id, w.Member.UserId));

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await w.Member.Put($"{w.Base}/voice/me", new { selfMute = i % 2 == 0, selfDeaf = false })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.Member.Put($"{w.Base}/voice/me", new { selfMute = false, selfDeaf = false })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode); // el del token, el suyo
    }

    [Fact]
    public async Task Si_livekit_falla_al_cambiar_de_canal_la_salida_queda_pendiente_y_se_reintenta()
    {
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        var w = await World.CreateAsync(f);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");
        await w.Member.Post(TokenUrl(w, a.Id));

        f.FakeRooms!.Fail = true;
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, b.Id))).StatusCode); // el token se emite igualmente
        Assert.Equal(1, await f.WithDbAsync(db => db.VoiceCleanups.CountAsync()));

        f.FakeRooms.Fail = false;
        await f.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        Assert.Equal(0, await f.WithDbAsync(db => db.VoiceCleanups.CountAsync()));
        Assert.True(f.FakeRooms.Count("RemoveParticipant", $"voice-{a.Id:N}", w.Member.UserId.ToString()) >= 2);
    }

    [Fact]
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
        Assert.DoesNotContain(token, logs);
        Assert.DoesNotContain("valor-privado", logs);
        Assert.DoesNotContain("firma-falsa", logs);
        Assert.DoesNotContain(f.LiveKitSecret, logs);
        Assert.DoesNotContain("Miembro", logs);
    }
}
