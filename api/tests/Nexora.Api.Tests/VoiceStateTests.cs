using System.Net;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

public class VoiceStateTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task El_estado_inicial_lista_todos_los_canales_de_voz_con_sus_participantes()
    {
        var w = await World.CreateAsync(factory);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");
        await PostWebhookAsync(factory, Joined(a.Id, w.Member.UserId, "PA_1", 1_000));
        await PostWebhookAsync(factory, Joined(a.Id, w.Admin.UserId, "PA_2", 2_000));

        // Un miembro que NO está en la sala ve quién hay en cada canal.
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.Equal([a.Id, b.Id], state.Select(s => s.ChannelId).ToArray()); // sin el canal de texto
        Assert.Equal(["Miembro", "Admin"], state[0].Participants.Select(p => p.DisplayName).ToArray()); // por orden de entrada
        Assert.Equal([w.Member.UserId, w.Admin.UserId], state[0].Participants.Select(p => p.UserId).ToArray());
        Assert.Empty(state[1].Participants);
        Assert.True(state[0].Version > 0);

        Assert.Equal(HttpStatusCode.NotFound, (await w.Outsider.Get($"{w.Base}/voice")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateAnonymous().GetAsync($"{w.Base}/voice")).StatusCode);
    }

    [Fact]
    public async Task El_estado_no_filtra_campos_de_mas()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId));

        var raw = await (await w.Owner.Get($"{w.Base}/voice")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(w.Member.Email, raw);
        Assert.DoesNotContain("PA_1", raw); // ni el sid de LiveKit
    }

    [Fact]
    public async Task Silenciarse_y_ensordecerse_actualiza_el_estado_y_avisa_a_todos()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);
        await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId));
        var joined = await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));

        Assert.Equal(HttpStatusCode.NoContent, (await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true, selfDeaf = false })).StatusCode);
        var muted = await owner.WaitForAsync(ChatEvents.VoiceStateChanged,
            p => p.GetProperty("participants")[0].GetProperty("selfMute").GetBoolean());
        Assert.False(muted.GetProperty("participants")[0].GetProperty("selfDeaf").GetBoolean());
        Assert.True(muted.GetProperty("version").GetInt64() > joined.GetProperty("version").GetInt64());

        // Ensordecerse implica silenciarse.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Member.Put($"{w.Base}/voice/me", new { selfMute = false, selfDeaf = true })).StatusCode);
        var deaf = await owner.WaitForAsync(ChatEvents.VoiceStateChanged,
            p => p.GetProperty("participants")[0].GetProperty("selfDeaf").GetBoolean());
        Assert.True(deaf.GetProperty("participants")[0].GetProperty("selfMute").GetBoolean());

        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.True(state.Single().Participants.Single().SelfDeaf);

        // Sin cambios no hay evento.
        var before = owner.Count(ChatEvents.VoiceStateChanged);
        await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true, selfDeaf = true });
        await Task.Delay(300);
        Assert.Equal(before, owner.Count(ChatEvents.VoiceStateChanged));
    }

    [Fact]
    public async Task Los_cambios_de_silencio_sobreviven_a_los_webhooks_repetidos_y_se_pierden_al_salir()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var join = Joined(voice.Id, w.Member.UserId);
        await PostWebhookAsync(factory, join);
        await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true, selfDeaf = false });
        await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId)); // otro joined de la misma sesión

        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.True(state.Single().Participants.Single().SelfMute);

        await PostWebhookAsync(factory, Left(voice.Id, w.Member.UserId));
        await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId, "PA_2", 5_000));
        state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.False(state.Single().Participants.Single().SelfMute);
    }

    [Fact]
    public async Task Solo_se_puede_cambiar_el_propio_estado_dentro_de_un_canal_de_voz_del_servidor()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId));
        var body = new { selfMute = true, selfDeaf = false };

        Assert.Equal(HttpStatusCode.Conflict, (await w.Admin.Put($"{w.Base}/voice/me", body)).StatusCode); // miembro, pero no está en la sala
        Assert.Equal(HttpStatusCode.NotFound, (await w.Outsider.Put($"{w.Base}/voice/me", body)).StatusCode); // no miembro
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Member.Put($"{w.Base}/voice/me", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateAnonymous().PutAsync($"{w.Base}/voice/me", null)).StatusCode);

        // Estar en una sala de OTRO servidor no vale.
        var other = await World.CreateAsync(factory);
        var otherVoice = await other.CreateChannelAsync();
        await factory.AddMemberAsync(other.ServerId, w.Admin, Nexora.Api.Servers.ServerRole.Member);
        await PostWebhookAsync(factory, Joined(otherVoice.Id, w.Admin.UserId));
        Assert.Equal(HttpStatusCode.Conflict, (await w.Admin.Put($"{w.Base}/voice/me", body)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Member.Put($"{w.Base}/voice/me", body)).StatusCode);
    }
}
