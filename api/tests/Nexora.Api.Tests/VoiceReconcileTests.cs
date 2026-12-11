using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using TUnit.Assertions.Enums;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

[NotInParallel(nameof(VoiceReconcileTests))]
public class VoiceReconcileTests
{
    private static async Task<(ApiFactory F, World W, Nexora.Api.Channels.ChannelResponse Voice, string Room)> SetupAsync()
    {
        var f = new ApiFactory();
        await f.InitializeAsync();
        var w = await World.CreateAsync(f);
        var voice = await w.CreateChannelAsync();
        return (f, w, voice, $"voice-{voice.Id:N}");
    }

    private static Task<int> RunAsync(ApiFactory f) =>
        f.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);

    [Test]
    public async Task Un_webhook_perdido_se_recupera_con_ListParticipants_y_se_avisa()
    {
        var (f, w, voice, room) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        f.FakeRooms!.Add(room, w.Member.UserId, "PA_1", 1_000);
        f.FakeRooms.Add(room, w.Admin.UserId, "PA_2", 2_000);

        await Assert.That(await RunAsync(f) > 0).IsTrue(); // ni un solo webhook: la sala solo existe en LiveKit

        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro", "Admin"));
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single().Participants.Count).IsEqualTo(2);

        await Assert.That(await RunAsync(f)).IsEqualTo(0); // estable: sin cambios no hay correcciones ni eventos
        await Assert.That(owner.Count(ChatEvents.VoiceStateChanged)).IsEqualTo(1);
    }

    [Test]
    public async Task Quien_ya_no_esta_en_livekit_desaparece_del_estado_y_el_silencio_se_conserva()
    {
        var (f, w, voice, room) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId, "PA_1", 1_000));
        await PostWebhookAsync(f, Joined(voice.Id, w.Admin.UserId, "PA_2", 2_000)); // su left se perdió
        await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true, selfDeaf = false });
        f.FakeRooms!.Add(room, w.Member.UserId, "PA_1", 1_000); // el miembro sigue en LiveKit; el admin no

        await Assert.That(await RunAsync(f) > 0).IsTrue();

        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single().Participants.Single().SelfMute).IsTrue();
    }

    [Test]
    public async Task Quien_ya_no_es_miembro_se_saca_de_la_sala_y_no_aparece()
    {
        var (f, w, voice, room) = await SetupAsync();
        await using var _ = f;
        f.FakeRooms!.Add(room, w.Outsider.UserId);
        f.FakeRooms.Add(room, w.Member.UserId, "PA_2", 2_000);
        f.FakeRooms.AddForeignIdentity(room); // identidad que no es de un usuario real

        await RunAsync(f);

        await Assert.That(f.FakeRooms.Count("RemoveParticipant", room, w.Outsider.UserId.ToString())).IsEqualTo(1);
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single().Participants.Select(p => p.UserId).ToArray()).IsEquivalentTo([w.Member.UserId], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Una_sala_de_un_canal_que_no_existe_se_borra()
    {
        var (f, _, _, _) = await SetupAsync();
        await using var _ = f;
        var orphan = $"voice-{Guid.NewGuid():N}";
        f.FakeRooms!.Add(orphan, Guid.NewGuid());

        await RunAsync(f);
        await Assert.That(f.FakeRooms.Count("DeleteRoom", orphan)).IsEqualTo(1);
    }

    [Test]
    public async Task Un_fallo_de_livekit_no_rompe_la_pasada_y_se_corrige_en_la_siguiente()
    {
        var (f, w, voice, room) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        f.FakeRooms!.Add(room, w.Member.UserId);

        f.FakeRooms.Fail = true;
        await Assert.That(await RunAsync(f)).IsEqualTo(0);
        f.FakeRooms.Fail = false;
        await Assert.That(await RunAsync(f) > 0).IsTrue();
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));
    }

    [Test]
    public async Task La_reconciliacion_corrige_screenSharing_con_las_pistas_reales()
    {
        var (f, w, voice, room) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        f.FakeRooms!.Add(room, w.Member.UserId, "PA_1", 1_000);
        f.FakeRooms.Add(room, w.Admin.UserId, "PA_2", 2_000);
        f.FakeRooms.SetScreenShare(room, w.Member.UserId, "TR_1"); // el track_published se perdió
        await RunAsync(f);
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, p => p.GetProperty("participants").EnumerateArray()
            .Count(x => x.GetProperty("screenSharing").GetBoolean()) == 1);
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Single().Participants.Where(p => p.ScreenSharing).Select(p => p.UserId).ToArray()).IsEquivalentTo([w.Member.UserId], CollectionOrdering.Matching);
        await Assert.That(await RunAsync(f)).IsEqualTo(0); // estable

        // El track_unpublished se perdió: ya no hay pista en LiveKit.
        f.FakeRooms.SetScreenShare(room, w.Member.UserId, null);
        await Assert.That(await RunAsync(f) > 0).IsTrue();
        state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        foreach (var p in state.Single().Participants)
            await Assert.That(p.ScreenSharing).IsFalse();

        // Y un track_published fantasma (sin pista real) se corrige también.
        await PostWebhookAsync(f, ScreenPublished(voice.Id, w.Admin.UserId, sid: "PA_2"));
        await Assert.That((await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>()).Single().Participants).Contains(p => p.ScreenSharing);
        await Assert.That(await RunAsync(f) > 0).IsTrue();
        state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        foreach (var p in state.Single().Participants)
            await Assert.That(p.ScreenSharing).IsFalse();
    }
}
