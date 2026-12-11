using System.Net;
using System.Text;
using Google.Protobuf;
using Livekit.Server.Sdk.Dotnet;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

[NotInParallel(nameof(VoiceWebhookTests))]
public class VoiceWebhookTests
{
    private static async Task<(ApiFactory F, World W, Nexora.Api.Channels.ChannelResponse Voice)> SetupAsync()
    {
        var f = new ApiFactory();
        await f.InitializeAsync();
        var w = await World.CreateAsync(f);
        return (f, w, await w.CreateChannelAsync());
    }

    private static Task<HttpResponseMessage> SendAsync(ApiFactory f, string body, string? authorization) =>
        f.CreateAnonymous().SendAsync(WebhookRequest(body, authorization));

    [Test]
    public async Task Con_firma_valida_se_acepta_y_el_estado_llega_a_todos_los_miembros()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner); // no está en la sala
        await using var outsider = await HubProbe.ConnectAsync(f, w.Outsider);

        await Assert.That(await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId))).IsEqualTo(HttpStatusCode.OK);

        var evt = await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));
        await Assert.That(evt.GetProperty("serverId").GetGuid()).IsEqualTo(w.ServerId);
        var participant = evt.GetProperty("participants")[0];
        await Assert.That(participant.GetProperty("userId").GetGuid()).IsEqualTo(w.Member.UserId);
        await Assert.That(participant.GetProperty("selfMute").GetBoolean()).IsFalse();
        await Assert.That(participant.GetProperty("selfDeaf").GetBoolean()).IsFalse();
        await Assert.That(evt.GetProperty("version").GetInt64() > 0).IsTrue();
        // Quien no es del servidor no recibe nada.
        await outsider.AssertNoneAsync(ChatEvents.VoiceStateChanged);

        await Assert.That(await PostWebhookAsync(f, Left(voice.Id, w.Member.UserId))).IsEqualTo(HttpStatusCode.OK);
        var left = await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id));
        await Assert.That(left.GetProperty("participants").EnumerateArray()).IsEmpty();
    }

    [Test]
    public async Task Rechaza_lo_no_firmado_lo_mal_firmado_y_el_cuerpo_manipulado()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        var body = JsonFormatter.Default.Format(Joined(voice.Id, w.Member.UserId));
        var bytes = Encoding.UTF8.GetBytes(body);

        // Sin cabecera
        await Assert.That((await SendAsync(f, body, null)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        // Basura
        await Assert.That((await SendAsync(f, body, "no-es-un-jwt")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        // Firmado con otro secreto
        var other = SignatureFor(f.LiveKitKey, Convert.ToHexString(Guid.NewGuid().ToByteArray()) + Convert.ToHexString(Guid.NewGuid().ToByteArray()), bytes);
        await Assert.That((await SendAsync(f, body, other)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        // Firmado por otra clave (issuer)
        await Assert.That((await SendAsync(f, body, SignatureFor("otra-clave", f.LiveKitSecret, bytes))).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        // Firma válida sin el hash del cuerpo
        await Assert.That((await SendAsync(f, body, SignatureFor(f.LiveKitKey, f.LiveKitSecret, bytes, includeHash: false))).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        // Cuerpo manipulado: la firma es de otro cuerpo (otro usuario)
        var good = SignatureFor(f.LiveKitKey, f.LiveKitSecret, bytes);
        var tampered = JsonFormatter.Default.Format(Joined(voice.Id, w.Admin.UserId));
        await Assert.That((await SendAsync(f, tampered, good)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        // Token de usuario de la propia API (también es un JWT firmado, pero no de LiveKit)
        await Assert.That((await SendAsync(f, body, w.Owner.AccessToken)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

        await owner.AssertNoneAsync(ChatEvents.VoiceStateChanged);
        var state = await (await w.Member.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single().Participants).IsEmpty();

        // Y con la firma correcta, el mismo cuerpo sí.
        await Assert.That((await SendAsync(f, body, good)).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Una_identidad_que_no_es_miembro_se_ignora_y_se_saca_de_la_sala()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);

        await Assert.That(await PostWebhookAsync(f, Joined(voice.Id, w.Outsider.UserId))).IsEqualTo(HttpStatusCode.OK); // usuario real, ajeno al servidor
        await Assert.That(await PostWebhookAsync(f, Event("participant_joined", voice.Id, "no-es-un-guid"))).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await PostWebhookAsync(f, Joined(voice.Id, Guid.NewGuid()))).IsEqualTo(HttpStatusCode.OK); // inexistente

        await owner.AssertNoneAsync(ChatEvents.VoiceStateChanged);
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single().Participants).IsEmpty();
        // Los que tienen forma de usuario se echan de la sala.
        await Assert.That(f.FakeRooms!.Count("RemoveParticipant", $"voice-{voice.Id:N}", w.Outsider.UserId.ToString())).IsEqualTo(1);
    }

    [Test]
    public async Task Ignora_eventos_de_salas_ajenas_o_de_canales_borrados_y_otros_tipos()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);

        var foreign = Joined(voice.Id, w.Member.UserId);
        foreign.Room.Name = "sala-de-otro-sistema";
        await Assert.That(await PostWebhookAsync(f, foreign)).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await PostWebhookAsync(f, Joined(Guid.NewGuid(), w.Member.UserId))).IsEqualTo(HttpStatusCode.OK); // canal inexistente
        await Assert.That(await PostWebhookAsync(f, Joined(w.GeneralChannelId, w.Member.UserId))).IsEqualTo(HttpStatusCode.OK); // canal de texto
        await Assert.That(await PostWebhookAsync(f, Event("track_published", voice.Id, w.Member.UserId.ToString()))).IsEqualTo(HttpStatusCode.OK);
        await owner.AssertNoneAsync(ChatEvents.VoiceStateChanged);
    }

    [Test]
    public async Task Un_left_de_una_sesion_anterior_no_expulsa_a_quien_ya_volvio_y_los_reenvios_no_duplican()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);

        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId, "PA_nuevo", 2_000));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));

        // Llega tarde el left de la sesión anterior: no hace nada.
        await PostWebhookAsync(f, Left(voice.Id, w.Member.UserId, "PA_viejo"));
        // Y llega tarde el joined de una sesión más antigua: tampoco.
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId, "PA_antiguo", 500));
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single().Participants).HasSingleItem();

        // Reenvío del mismo webhook (mismo id): se ignora.
        var evt = Joined(voice.Id, w.Admin.UserId, "PA_admin");
        await Assert.That(await PostWebhookAsync(f, evt)).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await PostWebhookAsync(f, evt)).IsEqualTo(HttpStatusCode.OK);
        await Task.Delay(300);
        await Assert.That(owner.Count(ChatEvents.VoiceStateChanged)).IsEqualTo(2);
    }

    [Test]
    public async Task Un_token_superado_por_otro_canal_no_registra_y_se_echa()
    {
        var (f, w, a) = await SetupAsync();
        await using var _ = f;
        var b = await w.CreateChannelAsync("b");
        await w.Member.Post(TokenUrl(w, a.Id));
        await w.Member.Post(TokenUrl(w, b.Id)); // el último token es el del canal b

        // Se conecta a la sala a con el token antiguo (aún vigente): no se registra y se echa.
        await Assert.That(await PostWebhookAsync(f, Joined(a.Id, w.Member.UserId))).IsEqualTo(HttpStatusCode.OK);
        var state = await (await w.Member.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        foreach (var s in state)
            await Assert.That(s.Participants).IsEmpty();
        await Assert.That(f.FakeRooms!.Count("RemoveParticipant", $"voice-{a.Id:N}", w.Member.UserId.ToString()) >= 2).IsTrue();

        // En el canal b sí.
        await Assert.That(await PostWebhookAsync(f, Joined(b.Id, w.Member.UserId))).IsEqualTo(HttpStatusCode.OK);
        state = await (await w.Member.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single(s => s.ChannelId == b.Id).Participants).HasSingleItem();
    }

    [Test]
    public async Task Room_finished_vacia_la_sala()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));
        await PostWebhookAsync(f, Joined(voice.Id, w.Admin.UserId, "PA_2", 2_000));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro", "Admin"));

        await Assert.That(await PostWebhookAsync(f, Event("room_finished", voice.Id))).IsEqualTo(HttpStatusCode.OK);
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id));
    }

    [Test]
    public async Task Un_cuerpo_enorme_se_rechaza()
    {
        var (f, _, _) = await SetupAsync();
        await using var __ = f;
        var body = new string('x', 100_000);
        var auth = SignatureFor(f.LiveKitKey, f.LiveKitSecret, Encoding.UTF8.GetBytes(body));
        await Assert.That((await SendAsync(f, body, auth)).StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);
    }

    private static Task<List<VoiceChannelState>> ListAsync(World w) =>
        w.Owner.Get($"{w.Base}/voice").ContinueWith(t => t.Result.ReadAsync<List<VoiceChannelState>>()).Unwrap();

    private static Func<System.Text.Json.JsonElement, bool> Sharing(Guid channelId, bool value) => p =>
        p.GetProperty("channelId").GetGuid() == channelId
        && p.GetProperty("participants").EnumerateArray().Any(x => x.GetProperty("screenSharing").GetBoolean() == value);

    [Test]
    public async Task La_pantalla_compartida_se_marca_con_track_published_y_se_quita_con_unpublished_o_al_salir()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner); // fuera de la llamada
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));
        var joined = await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));
        await Assert.That(joined.GetProperty("participants")[0].GetProperty("screenSharing").GetBoolean()).IsFalse();

        await Assert.That(await PostWebhookAsync(f, ScreenPublished(voice.Id, w.Member.UserId))).IsEqualTo(HttpStatusCode.OK);
        var on = await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Sharing(voice.Id, true));
        await Assert.That(on.GetProperty("version").GetInt64() > joined.GetProperty("version").GetInt64()).IsTrue();
        await Assert.That((await ListAsync(w)).Single().Participants.Single().ScreenSharing).IsTrue();

        await Assert.That(await PostWebhookAsync(f, ScreenUnpublished(voice.Id, w.Member.UserId))).IsEqualTo(HttpStatusCode.OK);
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Sharing(voice.Id, false));
        await Assert.That((await ListAsync(w)).Single().Participants.Single().ScreenSharing).IsFalse();

        // Al salir mientras transmite, el valor vuelve a false: al volver a entrar no transmite.
        await PostWebhookAsync(f, ScreenPublished(voice.Id, w.Member.UserId));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Sharing(voice.Id, true));
        await PostWebhookAsync(f, Left(voice.Id, w.Member.UserId));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id));
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId, "PA_2", 3_000));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Sharing(voice.Id, false));
        await Assert.That((await ListAsync(w)).Single().Participants.Single().ScreenSharing).IsFalse();
    }

    [Test]
    public async Task Las_pistas_que_no_son_de_pantalla_o_de_otra_sesion_y_los_reenvios_no_cambian_nada()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));
        var before = owner.Count(ChatEvents.VoiceStateChanged);

        foreach (var source in new[] { TrackSource.Microphone, TrackSource.Camera, TrackSource.ScreenShareAudio, TrackSource.Unknown })
            await Assert.That(await PostWebhookAsync(f, TrackEvent("track_published", voice.Id, w.Member.UserId, source))).IsEqualTo(HttpStatusCode.OK);
        // De otra sesión (sid) o de alguien que no está en la sala: nada.
        await Assert.That(await PostWebhookAsync(f, ScreenPublished(voice.Id, w.Member.UserId, sid: "PA_otra"))).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await PostWebhookAsync(f, ScreenPublished(voice.Id, w.Admin.UserId))).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await PostWebhookAsync(f, Event("track_published", voice.Id, w.Member.UserId.ToString()))).IsEqualTo(HttpStatusCode.OK); // sin pista
        await Task.Delay(300);
        await Assert.That(owner.Count(ChatEvents.VoiceStateChanged)).IsEqualTo(before);
        await Assert.That((await ListAsync(w)).Single().Participants.Single().ScreenSharing).IsFalse();

        // Reenvío del mismo webhook y repetición con otro id: un solo cambio.
        var published = ScreenPublished(voice.Id, w.Member.UserId);
        await PostWebhookAsync(f, published);
        await PostWebhookAsync(f, published);
        await PostWebhookAsync(f, ScreenPublished(voice.Id, w.Member.UserId));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Sharing(voice.Id, true));
        await Task.Delay(300);
        await Assert.That(owner.Count(ChatEvents.VoiceStateChanged)).IsEqualTo(before + 1);
    }

    [Test]
    public async Task Un_unpublished_de_una_pista_anterior_no_apaga_la_pista_nueva()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));
        await PostWebhookAsync(f, ScreenPublished(voice.Id, w.Member.UserId, "TR_a"));
        await PostWebhookAsync(f, ScreenPublished(voice.Id, w.Member.UserId, "TR_b"));
        await PostWebhookAsync(f, ScreenUnpublished(voice.Id, w.Member.UserId, "TR_a")); // llega tarde
        await Assert.That((await ListAsync(w)).Single().Participants.Single().ScreenSharing).IsTrue();

        await PostWebhookAsync(f, ScreenUnpublished(voice.Id, w.Member.UserId, "TR_b"));
        await Assert.That((await ListAsync(w)).Single().Participants.Single().ScreenSharing).IsFalse();
    }

    [Test]
    public async Task El_silencio_y_la_pantalla_se_conservan_entre_si()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));
        await PostWebhookAsync(f, ScreenPublished(voice.Id, w.Member.UserId));
        await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true, selfDeaf = false });

        var p = (await ListAsync(w)).Single().Participants.Single();
        await Assert.That(p.ScreenSharing).IsTrue();
        await Assert.That(p.SelfMute).IsTrue();
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId)); // reenvío de la entrada de la misma sesión: no la reinicia
        await Assert.That((await ListAsync(w)).Single().Participants.Single().ScreenSharing).IsTrue();
    }
}
