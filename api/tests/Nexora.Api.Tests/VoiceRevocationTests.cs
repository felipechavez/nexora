using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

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

    [Fact]
    public async Task Expulsar_saca_al_usuario_de_todas_las_salas_de_voz_del_servidor_y_actualiza_el_estado()
    {
        await using var s = await SetupAsync();
        await using var owner = await HubProbe.ConnectAsync(s.F, s.W.Owner);
        await PostWebhookAsync(s.F, Joined(s.A.Id, s.W.Member.UserId));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(s.A.Id, "Miembro"));

        Assert.Equal(HttpStatusCode.NoContent, (await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}")).StatusCode);

        var id = s.W.Member.UserId.ToString();
        Assert.Equal(1, s.Rooms.Count("RemoveParticipant", s.RoomA, id));
        Assert.Equal(1, s.Rooms.Count("RemoveParticipant", s.RoomB, id));
        Assert.Equal(2, s.Rooms.Count("RemoveParticipant")); // ni la sala de texto ni de otros usuarios
        Assert.Equal(0, await PendingAsync(s));
        // Los demás dejan de verlo en la sala sin esperar al webhook.
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(s.A.Id));
    }

    [Fact]
    public async Task Abandonar_saca_al_usuario_de_las_salas_de_voz()
    {
        await using var s = await SetupAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await s.W.Member.Delete($"{s.W.Base}/members/me")).StatusCode);

        var id = s.W.Member.UserId.ToString();
        Assert.Equal(1, s.Rooms.Count("RemoveParticipant", s.RoomA, id));
        Assert.Equal(1, s.Rooms.Count("RemoveParticipant", s.RoomB, id));
        Assert.Equal(0, await PendingAsync(s));
    }

    [Fact]
    public async Task Borrar_un_canal_de_voz_borra_su_sala_y_el_de_texto_no_toca_livekit()
    {
        await using var s = await SetupAsync();
        await PostWebhookAsync(s.F, Joined(s.A.Id, s.W.Member.UserId));

        Assert.Equal(HttpStatusCode.NoContent, (await s.W.Owner.Delete($"{s.W.Base}/channels/{s.A.Id}")).StatusCode);
        Assert.Equal(1, s.Rooms.Count("DeleteRoom", s.RoomA));
        Assert.Single(s.Rooms.Calls);
        Assert.Equal(0, await PendingAsync(s));
        var state = await (await s.W.Owner.Get($"{s.W.Base}/voice")).ReadAsync<List<VoiceChannelState>>();
        Assert.Equal([s.B.Id], state.Select(x => x.ChannelId).ToArray());

        Assert.Equal(HttpStatusCode.NoContent, (await s.W.Owner.Delete($"{s.W.Base}/channels/{s.W.GeneralChannelId}")).StatusCode);
        Assert.Single(s.Rooms.Calls);
        // Un canal inexistente no deja nada pendiente (la transacción se deshace).
        Assert.Equal(HttpStatusCode.NotFound, (await s.W.Owner.Delete($"{s.W.Base}/channels/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(0, await PendingAsync(s));
    }

    [Fact]
    public async Task Borrar_el_servidor_borra_todas_sus_salas()
    {
        await using var s = await SetupAsync();
        var other = await World.CreateAsync(s.F);
        var otherVoice = await other.CreateChannelAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await s.W.Owner.Delete(s.W.Base)).StatusCode);
        Assert.Equal(1, s.Rooms.Count("DeleteRoom", s.RoomA));
        Assert.Equal(1, s.Rooms.Count("DeleteRoom", s.RoomB));
        Assert.Equal(0, s.Rooms.Count("DeleteRoom", $"voice-{otherVoice.Id:N}")); // otros servidores, intactos
        Assert.Equal(2, s.Rooms.Calls.Count);
        Assert.Equal(0, await PendingAsync(s));
    }

    [Fact]
    public async Task Si_livekit_falla_la_revocacion_queda_anotada_y_se_reintenta()
    {
        await using var s = await SetupAsync();
        s.Rooms.Fail = true;

        Assert.Equal(HttpStatusCode.NoContent, (await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await s.W.Owner.Delete($"{s.W.Base}/channels/{s.B.Id}")).StatusCode);
        Assert.Equal(2, await PendingAsync(s)); // un usuario fuera de todas las salas y una sala por borrar

        var reconciler = s.F.Services.GetRequiredService<VoiceReconciliationService>();
        await reconciler.RunOnceAsync(default);
        Assert.Equal(2, await PendingAsync(s)); // sigue caído: se conserva

        s.Rooms.Fail = false;
        await reconciler.RunOnceAsync(default);
        Assert.Equal(0, await PendingAsync(s));
        Assert.True(s.Rooms.Count("RemoveParticipant", s.RoomA, s.W.Member.UserId.ToString()) >= 2);
        Assert.True(s.Rooms.Count("DeleteRoom", s.RoomB) >= 2);
    }

    [Fact]
    public async Task Un_servidor_borrado_con_livekit_caido_se_limpia_despues()
    {
        await using var s = await SetupAsync();
        s.Rooms.Fail = true;
        Assert.Equal(HttpStatusCode.NoContent, (await s.W.Owner.Delete(s.W.Base)).StatusCode);
        Assert.Equal(2, await PendingAsync(s));

        s.Rooms.Fail = false;
        await s.F.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        Assert.Equal(0, await PendingAsync(s));
        Assert.Equal(4, s.Rooms.Count("DeleteRoom")); // 2 intentos fallidos + 2 buenos
    }

    [Fact]
    public async Task Ninguna_respuesta_espera_sin_tope_a_livekit()
    {
        await using var s = await SetupAsync(f => f.Settings["LiveKit:RequestTimeoutSeconds"] = "1");
        s.Rooms.DelayMs = 30_000; // LiveKit cuelga

        var clock = Stopwatch.StartNew();
        Assert.Equal(HttpStatusCode.NoContent, (await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await s.W.Owner.Delete($"{s.W.Base}/channels/{s.A.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.W.Admin.Post(TokenUrl(s.W, s.B.Id))).StatusCode);
        var c = await s.W.CreateChannelAsync("c");
        Assert.Equal(HttpStatusCode.OK, (await s.W.Admin.Post(TokenUrl(s.W, c.Id))).StatusCode);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(12), $"Tardó {clock.Elapsed}");

        s.Rooms.DelayMs = 0;
        await s.F.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        Assert.Equal(0, await PendingAsync(s));
    }

    [Fact]
    public async Task Una_limpieza_pendiente_no_expulsa_a_quien_ya_volvio_al_servidor_o_al_canal()
    {
        await using var s = await SetupAsync();
        s.Rooms.Fail = true;
        await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}"); // quedan anotadas las salidas
        var invite = await s.W.CreateInviteAsync();
        Assert.Equal(HttpStatusCode.OK, (await s.W.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode); // vuelve
        Assert.Equal(1, await PendingAsync(s));
        var before = s.Rooms.Count("RemoveParticipant");

        s.Rooms.Fail = false;
        await s.F.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        Assert.Equal(0, await PendingAsync(s)); // descartada
        Assert.Equal(before, s.Rooms.Count("RemoveParticipant")); // sin llamar a LiveKit

        // Salida de un canal anterior pendiente, pero el usuario volvió a pedir el token de ese canal.
        s.Rooms.Fail = true;
        await s.W.Member.Post(TokenUrl(s.W, s.A.Id));
        await s.W.Member.Post(TokenUrl(s.W, s.B.Id)); // saca de A (falla: queda anotada)
        Assert.Equal(1, await PendingAsync(s));
        s.Rooms.Fail = false;
        await s.W.Member.Post(TokenUrl(s.W, s.A.Id)); // vuelve a A
        var callsA = s.Rooms.Count("RemoveParticipant", s.RoomA, s.W.Member.UserId.ToString());
        await s.F.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        Assert.Equal(0, await PendingAsync(s));
        Assert.Equal(callsA, s.Rooms.Count("RemoveParticipant", s.RoomA, s.W.Member.UserId.ToString())); // la de A se descartó
    }

    [Fact]
    public async Task Las_limpiezas_que_llevan_demasiado_tiempo_fallando_se_descartan()
    {
        await using var s = await SetupAsync();
        s.Rooms.Fail = true;
        await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}");
        await s.F.WithDbAsync(db => db.VoiceCleanups.ExecuteUpdateAsync(
            u => u.SetProperty(c => c.CreatedAt, DateTimeOffset.UtcNow.AddHours(-25))));

        await s.F.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        Assert.Equal(0, await PendingAsync(s));
    }

    [Fact]
    public async Task Quien_vuelve_a_unirse_tras_ser_expulsado_no_es_afectado_por_limpiezas_ya_resueltas()
    {
        await using var s = await SetupAsync();
        await s.W.Owner.Delete($"{s.W.Base}/members/{s.W.Member.UserId}");
        var invite = await s.W.CreateInviteAsync();
        Assert.Equal(HttpStatusCode.OK, (await s.W.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await s.W.Member.Post(TokenUrl(s.W, s.A.Id))).StatusCode);
        Assert.Equal(0, await PendingAsync(s));
    }
}
