using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using TUnit.Assertions.Enums;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

[NotInParallel(nameof(VoiceRevocationTests))]
public class VoiceRevocationTests
{
    private sealed record Setup(ApiFactory F, World W, Nexora.Api.Channels.ChannelResponse A, Nexora.Api.Channels.ChannelResponse B) : IAsyncDisposable
    {
        public FakeLiveKitRooms Rooms => F.FakeRooms!;
        public string RoomA => $"voice-{A.Id:N}";
        public string RoomB => $"voice-{B.Id:N}";
        public ValueTask DisposeAsync() => F.DisposeAsync();
    }

    private static async Task<Setup> SetupAsync(Action<ApiFactory>? configure = null)
    {
        var f = new ApiFactory();
        await f.InitializeAsync();
        configure?.Invoke(f);
        var w = await World.CreateAsync(f);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");
        return new Setup(f, w, a, b);
    }

    private static Task<int> PendingAsync(Setup s) => s.F.WithDbAsync(db => db.VoiceCleanups.CountAsync());

    [Test]
    public async Task Expulsar_saca_al_usuario_de_todas_las_salas_de_voz_del_servidor_y_actualiza_el_estado()
    {
        await using var s = await SetupAsync();
        await using var owner = await HubProbe.ConnectAsync(s.F, s.W.Owner);
        await PostWebhookAsync(s.F, Joined(s.A.Id, s.W.Member.UserId));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(s.A.Id, "Miembro"));

        await Assert.That((await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        var id = s.W.Member.UserId.ToString();
        await Assert.That(s.Rooms.Count("RemoveParticipant", s.RoomA, id)).IsEqualTo(1);
        await Assert.That(s.Rooms.Count("RemoveParticipant", s.RoomB, id)).IsEqualTo(1);
        await Assert.That(s.Rooms.Count("RemoveParticipant")).IsEqualTo(2); // ni la sala de texto ni de otros usuarios
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
        // Los demás dejan de verlo en la sala sin esperar al webhook.
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(s.A.Id));
    }

    [Test]
    public async Task Abandonar_saca_al_usuario_de_las_salas_de_voz()
    {
        await using var s = await SetupAsync();
        await Assert.That((await s.W.Member.Delete($"{s.W.Base}/members/me")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        var id = s.W.Member.UserId.ToString();
        await Assert.That(s.Rooms.Count("RemoveParticipant", s.RoomA, id)).IsEqualTo(1);
        await Assert.That(s.Rooms.Count("RemoveParticipant", s.RoomB, id)).IsEqualTo(1);
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
    }

    [Test]
    public async Task Borrar_un_canal_de_voz_borra_su_sala_y_el_de_texto_no_toca_livekit()
    {
        await using var s = await SetupAsync();
        await PostWebhookAsync(s.F, Joined(s.A.Id, s.W.Member.UserId));

        await Assert.That((await s.W.Owner.Delete($"{s.W.Base}/channels/{s.A.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(s.Rooms.Count("DeleteRoom", s.RoomA)).IsEqualTo(1);
        await Assert.That(s.Rooms.Calls).HasSingleItem();
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
        var state = await (await s.W.Owner.Get($"{s.W.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        await Assert.That(state.Select(x => x.ChannelId).ToArray()).IsEquivalentTo([s.B.Id], CollectionOrdering.Matching);

        await Assert.That((await s.W.Owner.Delete($"{s.W.Base}/channels/{s.W.GeneralChannelId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(s.Rooms.Calls).HasSingleItem();
        // Un canal inexistente no deja nada pendiente (la transacción se deshace).
        await Assert.That((await s.W.Owner.Delete($"{s.W.Base}/channels/{Guid.NewGuid()}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
    }

    [Test]
    public async Task Borrar_el_servidor_borra_todas_sus_salas()
    {
        await using var s = await SetupAsync();
        var other = await World.CreateAsync(s.F);
        var otherVoice = await other.CreateChannelAsync();

        await Assert.That((await s.W.Owner.Delete(s.W.Base)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(s.Rooms.Count("DeleteRoom", s.RoomA)).IsEqualTo(1);
        await Assert.That(s.Rooms.Count("DeleteRoom", s.RoomB)).IsEqualTo(1);
        await Assert.That(s.Rooms.Count("DeleteRoom", $"voice-{otherVoice.Id:N}")).IsEqualTo(0); // otros servidores, intactos
        await Assert.That(s.Rooms.Calls.Count).IsEqualTo(2);
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
    }

    [Test]
    public async Task Si_livekit_falla_la_revocacion_queda_anotada_y_se_reintenta()
    {
        await using var s = await SetupAsync();
        s.Rooms.Fail = true;

        await Assert.That((await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await s.W.Owner.Delete($"{s.W.Base}/channels/{s.B.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await PendingAsync(s)).IsEqualTo(2); // un usuario fuera de todas las salas y una sala por borrar

        var reconciler = s.F.Services.GetRequiredService<VoiceReconciliationService>();
        await reconciler.RunOnceAsync(default);
        await Assert.That(await PendingAsync(s)).IsEqualTo(2); // sigue caído: se conserva

        s.Rooms.Fail = false;
        await reconciler.RunOnceAsync(default);
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
        await Assert.That(s.Rooms.Count("RemoveParticipant", s.RoomA, s.W.Member.UserId.ToString()) >= 2).IsTrue();
        await Assert.That(s.Rooms.Count("DeleteRoom", s.RoomB) >= 2).IsTrue();
    }

    [Test]
    public async Task Un_servidor_borrado_con_livekit_caido_se_limpia_despues()
    {
        await using var s = await SetupAsync();
        s.Rooms.Fail = true;
        await Assert.That((await s.W.Owner.Delete(s.W.Base)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await PendingAsync(s)).IsEqualTo(2);

        s.Rooms.Fail = false;
        await s.F.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
        await Assert.That(s.Rooms.Count("DeleteRoom")).IsEqualTo(4); // 2 intentos fallidos + 2 buenos
    }

    [Test]
    public async Task Ninguna_respuesta_espera_sin_tope_a_livekit()
    {
        await using var s = await SetupAsync(f => f.Settings["LiveKit:RequestTimeoutSeconds"] = "1");
        s.Rooms.DelayMs = 30_000; // LiveKit cuelga

        var clock = Stopwatch.StartNew();
        await Assert.That((await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await s.W.Owner.Delete($"{s.W.Base}/channels/{s.A.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await s.W.Admin.Post(TokenUrl(s.W, s.B.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        var c = await s.W.CreateChannelAsync("c");
        await Assert.That((await s.W.Admin.Post(TokenUrl(s.W, c.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(clock.Elapsed < TimeSpan.FromSeconds(12)).IsTrue().Because($"Tardó {clock.Elapsed}");

        s.Rooms.DelayMs = 0;
        await s.F.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
    }

    [Test]
    public async Task Una_limpieza_pendiente_no_expulsa_a_quien_ya_volvio_al_servidor_o_al_canal()
    {
        await using var s = await SetupAsync();
        s.Rooms.Fail = true;
        await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}"); // quedan anotadas las salidas
        var invite = await s.W.CreateInviteAsync();
        await Assert.That((await s.W.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK); // vuelve
        await Assert.That(await PendingAsync(s)).IsEqualTo(1);
        var before = s.Rooms.Count("RemoveParticipant");

        s.Rooms.Fail = false;
        await s.F.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        await Assert.That(await PendingAsync(s)).IsEqualTo(0); // descartada
        await Assert.That(s.Rooms.Count("RemoveParticipant")).IsEqualTo(before); // sin llamar a LiveKit

        // Salida de un canal anterior pendiente, pero el usuario volvió a pedir el token de ese canal.
        s.Rooms.Fail = true;
        await s.W.Member.Post(TokenUrl(s.W, s.A.Id));
        await s.W.Member.Post(TokenUrl(s.W, s.B.Id)); // saca de A (falla: queda anotada)
        await Assert.That(await PendingAsync(s)).IsEqualTo(1);
        s.Rooms.Fail = false;
        await s.W.Member.Post(TokenUrl(s.W, s.A.Id)); // vuelve a A
        var callsA = s.Rooms.Count("RemoveParticipant", s.RoomA, s.W.Member.UserId.ToString());
        await s.F.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
        await Assert.That(s.Rooms.Count("RemoveParticipant", s.RoomA, s.W.Member.UserId.ToString())).IsEqualTo(callsA); // la de A se descartó
    }

    [Test]
    public async Task Las_limpiezas_que_llevan_demasiado_tiempo_fallando_se_descartan()
    {
        await using var s = await SetupAsync();
        s.Rooms.Fail = true;
        await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}");
        await s.F.WithDbAsync(db => db.VoiceCleanups.ExecuteUpdateAsync(
            u => u.SetProperty(c => c.CreatedAt, DateTimeOffset.UtcNow.AddHours(-25))));

        await s.F.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
    }

    [Test]
    public async Task Quien_vuelve_a_unirse_tras_ser_expulsado_no_es_afectado_por_limpiezas_ya_resueltas()
    {
        await using var s = await SetupAsync();
        await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}");
        var invite = await s.W.CreateInviteAsync();
        await Assert.That((await s.W.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);

        await Assert.That((await s.W.Member.Post(TokenUrl(s.W, s.A.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await PendingAsync(s)).IsEqualTo(0);
    }
}
