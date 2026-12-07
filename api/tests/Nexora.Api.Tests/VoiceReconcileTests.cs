using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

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

    [Fact]
    public async Task Un_webhook_perdido_se_recupera_con_ListParticipants_y_se_avisa()
    {
        var (f, w, voice, room) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        f.FakeRooms!.Add(room, w.Member.UserId, "PA_1", 1_000);
        f.FakeRooms.Add(room, w.Admin.UserId, "PA_2", 2_000);

        Assert.True(await RunAsync(f) > 0); // ni un solo webhook: la sala solo existe en LiveKit

        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro", "Admin"));
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.Equal(2, state.Single().Participants.Count);

        Assert.Equal(0, await RunAsync(f)); // estable: sin cambios no hay correcciones ni eventos
        Assert.Equal(1, owner.Count(ChatEvents.VoiceStateChanged));
    }

    [Fact]
    public async Task Quien_ya_no_esta_en_livekit_desaparece_del_estado_y_el_silencio_se_conserva()
    {
        var (f, w, voice, room) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId, "PA_1", 1_000));
        await PostWebhookAsync(f, Joined(voice.Id, w.Admin.UserId, "PA_2", 2_000)); // su left se perdió
        await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true, selfDeaf = false });
        f.FakeRooms!.Add(room, w.Member.UserId, "PA_1", 1_000); // el miembro sigue en LiveKit; el admin no

        Assert.True(await RunAsync(f) > 0);

        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.True(state.Single().Participants.Single().SelfMute);
    }

    [Fact]
    public async Task Quien_ya_no_es_miembro_se_saca_de_la_sala_y_no_aparece()
    {
        var (f, w, voice, room) = await SetupAsync();
        await using var _ = f;
        f.FakeRooms!.Add(room, w.Outsider.UserId);
        f.FakeRooms.Add(room, w.Member.UserId, "PA_2", 2_000);
        f.FakeRooms.AddForeignIdentity(room); // identidad que no es de un usuario real

        await RunAsync(f);

        Assert.Equal(1, f.FakeRooms.Count("RemoveParticipant", room, w.Outsider.UserId.ToString()));
        var state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.Equal([w.Member.UserId], state.Single().Participants.Select(p => p.UserId).ToArray());
    }

    [Fact]
    public async Task Una_sala_de_un_canal_que_no_existe_se_borra()
    {
        var (f, _, _, _) = await SetupAsync();
        await using var _ = f;
        var orphan = $"voice-{Guid.NewGuid():N}";
        f.FakeRooms!.Add(orphan, Guid.NewGuid());

        await RunAsync(f);
        Assert.Equal(1, f.FakeRooms.Count("DeleteRoom", orphan));
    }

    [Fact]
    public async Task Un_fallo_de_livekit_no_rompe_la_pasada_y_se_corrige_en_la_siguiente()
    {
        var (f, w, voice, room) = await SetupAsync();
        await using var _ = f;
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        f.FakeRooms!.Add(room, w.Member.UserId);

        f.FakeRooms.Fail = true;
        Assert.Equal(0, await RunAsync(f));
        f.FakeRooms.Fail = false;
        Assert.True(await RunAsync(f) > 0);
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(voice.Id, "Miembro"));
    }

    [Fact]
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
        Assert.Equal([w.Member.UserId], state.Single().Participants.Where(p => p.ScreenSharing).Select(p => p.UserId).ToArray());
        Assert.Equal(0, await RunAsync(f)); // estable

        // El track_unpublished se perdió: ya no hay pista en LiveKit.
        f.FakeRooms.SetScreenShare(room, w.Member.UserId, null);
        Assert.True(await RunAsync(f) > 0);
        state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.All(state.Single().Participants, p => Assert.False(p.ScreenSharing));

        // Y un track_published fantasma (sin pista real) se corrige también.
        await PostWebhookAsync(f, ScreenPublished(voice.Id, w.Admin.UserId, sid: "PA_2"));
        Assert.Contains((await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>()).Single().Participants, p => p.ScreenSharing);
        Assert.True(await RunAsync(f) > 0);
        state = await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.All(state.Single().Participants, p => Assert.False(p.ScreenSharing));
    }
}
