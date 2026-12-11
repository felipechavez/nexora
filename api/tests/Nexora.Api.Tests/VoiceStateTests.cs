using System.Net;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using TUnit.Assertions.Enums;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(VoiceStateTests))]
[ParallelGroup(Tandas.T2)]
public class VoiceStateTests(ApiFactory factory)
{
    [Test]
    public async Task El_estado_inicial_lista_todos_los_canales_de_voz_con_sus_participantes()
    {
        var w = await World.CreateAsync(factory);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");
        await PostWebhookAsync(factory, Joined(a.Id, w.Member.UserId, "PA_1", 1_000));
        await PostWebhookAsync(factory, Joined(a.Id, w.Admin.UserId, "PA_2", 2_000));

        // Un miembro que NO está en la sala ve quién hay en cada canal.
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Select(s => s.ChannelId).ToArray()).IsEquivalentTo([a.Id, b.Id], CollectionOrdering.Matching); // sin el canal de texto
        await Assert.That(state[0].Participants.Select(p => p.DisplayName).ToArray()).IsEquivalentTo(["Miembro", "Admin"], CollectionOrdering.Matching); // por orden de entrada
        await Assert.That(state[0].Participants.Select(p => p.UserId).ToArray()).IsEquivalentTo([w.Member.UserId, w.Admin.UserId], CollectionOrdering.Matching);
        await Assert.That(state[1].Participants).IsEmpty();
        await Assert.That(state[0].Version > 0).IsTrue();

        await Assert.That((await w.Outsider.Get($"{w.Base}/voice")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await factory.CreateAnonymous().GetAsync($"{w.Base}/voice")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task El_estado_no_filtra_campos_de_mas()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId));

        var raw = await (await w.Owner.Get($"{w.Base}/voice")).Content.ReadAsStringAsync();
        await Assert.That(raw).DoesNotContain(w.Member.Email);
        await Assert.That(raw).DoesNotContain("PA_1"); // ni el sid de LiveKit
    }

    [Test]
    public async Task Silenciarse_y_ensordecerse_actualiza_el_estado_y_avisa_a_todos()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);
        await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId));
        var joined = await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));

        await Assert.That((await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true, selfDeaf = false })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        var muted = await owner.WaitForAsync(ChatEvents.VoiceStateChanged,
            p => p.GetProperty("participants")[0].GetProperty("selfMute").GetBoolean());
        await Assert.That(muted.GetProperty("participants")[0].GetProperty("selfDeaf").GetBoolean()).IsFalse();
        await Assert.That(muted.GetProperty("version").GetInt64() > joined.GetProperty("version").GetInt64()).IsTrue();

        // Ensordecerse implica silenciarse.
        await Assert.That((await w.Member.Put($"{w.Base}/voice/me", new { selfMute = false, selfDeaf = true })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        var deaf = await owner.WaitForAsync(ChatEvents.VoiceStateChanged,
            p => p.GetProperty("participants")[0].GetProperty("selfDeaf").GetBoolean());
        await Assert.That(deaf.GetProperty("participants")[0].GetProperty("selfMute").GetBoolean()).IsTrue();

        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single().Participants.Single().SelfDeaf).IsTrue();

        // Sin cambios no hay evento.
        var before = owner.Count(ChatEvents.VoiceStateChanged);
        await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true, selfDeaf = true });
        await Task.Delay(300);
        await Assert.That(owner.Count(ChatEvents.VoiceStateChanged)).IsEqualTo(before);
    }

    [Test]
    public async Task Los_cambios_de_silencio_sobreviven_a_los_webhooks_repetidos_y_se_pierden_al_salir()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var join = Joined(voice.Id, w.Member.UserId);
        await PostWebhookAsync(factory, join);
        await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true, selfDeaf = false });
        await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId)); // otro joined de la misma sesión

        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single().Participants.Single().SelfMute).IsTrue();

        await PostWebhookAsync(factory, Left(voice.Id, w.Member.UserId));
        await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId, "PA_2", 5_000));
        state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single().Participants.Single().SelfMute).IsFalse();
    }

    [Test]
    public async Task Solo_se_puede_cambiar_el_propio_estado_dentro_de_un_canal_de_voz_del_servidor()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId));
        var body = new { selfMute = true, selfDeaf = false };

        await Assert.That((await w.Admin.Put($"{w.Base}/voice/me", body)).StatusCode).IsEqualTo(HttpStatusCode.Conflict); // miembro, pero no está en la sala
        await Assert.That((await w.Outsider.Put($"{w.Base}/voice/me", body)).StatusCode).IsEqualTo(HttpStatusCode.NotFound); // no miembro
        await Assert.That((await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Member.Put($"{w.Base}/voice/me", new { })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await factory.CreateAnonymous().PutAsync($"{w.Base}/voice/me", null)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

        // Estar en una sala de OTRO servidor no vale.
        var other = await World.CreateAsync(factory);
        var otherVoice = await other.CreateChannelAsync();
        await factory.AddMemberAsync(other.ServerId, w.Admin, Nexora.Api.Servers.ServerRole.Member);
        await PostWebhookAsync(factory, Joined(otherVoice.Id, w.Admin.UserId));
        await Assert.That((await w.Admin.Put($"{w.Base}/voice/me", body)).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That((await w.Member.Put($"{w.Base}/voice/me", body)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
    }
}
