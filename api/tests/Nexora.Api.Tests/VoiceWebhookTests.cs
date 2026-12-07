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

    [Fact]
    public async Task Con_firma_valida_se_acepta_y_el_estado_llega_a_todos_los_miembros()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner); // no está en la sala
        await using var outsider = await HubProbe.ConnectAsync(f, w.Outsider);

        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId)));

        var evt = await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));
        Assert.Equal(w.ServerId, evt.GetProperty("serverId").GetGuid());
        var participant = evt.GetProperty("participants")[0];
        Assert.Equal(w.Member.UserId, participant.GetProperty("userId").GetGuid());
        Assert.False(participant.GetProperty("selfMute").GetBoolean());
        Assert.False(participant.GetProperty("selfDeaf").GetBoolean());
        Assert.True(evt.GetProperty("version").GetInt64() > 0);
        // Quien no es del servidor no recibe nada.
        await outsider.AssertNoneAsync(ChatEvents.VoiceStateChanged);

        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Left(voice.Id, w.Member.UserId)));
        var left = await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id));
        Assert.Empty(left.GetProperty("participants").EnumerateArray());
    }

    [Fact]
    public async Task Rechaza_lo_no_firmado_lo_mal_firmado_y_el_cuerpo_manipulado()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        var body = JsonFormatter.Default.Format(Joined(voice.Id, w.Member.UserId));
        var bytes = Encoding.UTF8.GetBytes(body);

        // Sin cabecera
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(f, body, null)).StatusCode);
        // Basura
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(f, body, "no-es-un-jwt")).StatusCode);
        // Firmado con otro secreto
        var other = SignatureFor(f.LiveKitKey, Convert.ToHexString(Guid.NewGuid().ToByteArray()) + Convert.ToHexString(Guid.NewGuid().ToByteArray()), bytes);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(f, body, other)).StatusCode);
        // Firmado por otra clave (issuer)
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(f, body, SignatureFor("otra-clave", f.LiveKitSecret, bytes))).StatusCode);
        // Firma válida sin el hash del cuerpo
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(f, body, SignatureFor(f.LiveKitKey, f.LiveKitSecret, bytes, includeHash: false))).StatusCode);
        // Cuerpo manipulado: la firma es de otro cuerpo (otro usuario)
        var good = SignatureFor(f.LiveKitKey, f.LiveKitSecret, bytes);
        var tampered = JsonFormatter.Default.Format(Joined(voice.Id, w.Admin.UserId));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(f, tampered, good)).StatusCode);
        // Token de usuario de la propia API (también es un JWT firmado, pero no de LiveKit)
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(f, body, w.Owner.AccessToken)).StatusCode);

        await owner.AssertNoneAsync(ChatEvents.VoiceStateChanged);
        var state = await (await w.Member.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.Empty(state.Single().Participants);

        // Y con la firma correcta, el mismo cuerpo sí.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(f, body, good)).StatusCode);
    }

    [Fact]
    public async Task Una_identidad_que_no_es_miembro_se_ignora_y_se_saca_de_la_sala()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);

        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Joined(voice.Id, w.Outsider.UserId))); // usuario real, ajeno al servidor
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Event("participant_joined", voice.Id, "no-es-un-guid")));
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Joined(voice.Id, Guid.NewGuid()))); // inexistente

        await owner.AssertNoneAsync(ChatEvents.VoiceStateChanged);
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.Empty(state.Single().Participants);
        // Los que tienen forma de usuario se echan de la sala.
        Assert.Equal(1, f.FakeRooms!.Count("RemoveParticipant", $"voice-{voice.Id:N}", w.Outsider.UserId.ToString()));
    }

    [Fact]
    public async Task Ignora_eventos_de_salas_ajenas_o_de_canales_borrados_y_otros_tipos()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);

        var foreign = Joined(voice.Id, w.Member.UserId);
        foreign.Room.Name = "sala-de-otro-sistema";
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, foreign));
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Joined(Guid.NewGuid(), w.Member.UserId))); // canal inexistente
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Joined(w.GeneralChannelId, w.Member.UserId))); // canal de texto
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Event("track_published", voice.Id, w.Member.UserId.ToString())));
        await owner.AssertNoneAsync(ChatEvents.VoiceStateChanged);
    }

    [Fact]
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
        Assert.Single(state.Single().Participants);

        // Reenvío del mismo webhook (mismo id): se ignora.
        var evt = Joined(voice.Id, w.Admin.UserId, "PA_admin");
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, evt));
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, evt));
        await Task.Delay(300);
        Assert.Equal(2, owner.Count(ChatEvents.VoiceStateChanged));
    }

    [Fact]
    public async Task Un_token_superado_por_otro_canal_no_registra_y_se_echa()
    {
        var (f, w, a) = await SetupAsync();
        await using var _ = f;
        var b = await w.CreateChannelAsync("b");
        await w.Member.Post(TokenUrl(w, a.Id));
        await w.Member.Post(TokenUrl(w, b.Id)); // el último token es el del canal b

        // Se conecta a la sala a con el token antiguo (aún vigente): no se registra y se echa.
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Joined(a.Id, w.Member.UserId)));
        var state = await (await w.Member.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.All(state, s => Assert.Empty(s.Participants));
        Assert.True(f.FakeRooms!.Count("RemoveParticipant", $"voice-{a.Id:N}", w.Member.UserId.ToString()) >= 2);

        // En el canal b sí.
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Joined(b.Id, w.Member.UserId)));
        state = await (await w.Member.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.Single(state.Single(s => s.ChannelId == b.Id).Participants);
    }

    [Fact]
    public async Task Room_finished_vacia_la_sala()
    {
        var (f, w, voice) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));
        await PostWebhookAsync(f, Joined(voice.Id, w.Admin.UserId, "PA_2", 2_000));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro", "Admin"));

        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(f, Event("room_finished", voice.Id)));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id));
    }

    [Fact]
    public async Task Un_cuerpo_enorme_se_rechaza()
    {
        var (f, _, _) = await SetupAsync();
        await using var __ = f;
        var body = new string('x', 100_000);
        var auth = SignatureFor(f.LiveKitKey, f.LiveKitSecret, Encoding.UTF8.GetBytes(body));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await SendAsync(f, body, auth)).StatusCode);
    }
}
