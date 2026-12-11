using System.Net;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Channels;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using TUnit.Assertions.Enums;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

/// <summary>
/// Indicador e2ee de los canales de voz. El servidor solo guarda un booleano: la contraseña que cifra los medios la
/// acuerdan los participantes fuera de la aplicación y nunca llega aquí.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(ChannelE2eeTests))]
[ParallelGroup(Tandas.T3)]
public class ChannelE2eeTests(ApiFactory factory)
{
    private FakeLiveKitRooms Rooms => factory.FakeRooms!;
    private static string RoomOf(ChannelResponse c) => $"voice-{c.Id:N}";

    [Test]
    public async Task Un_admin_crea_un_canal_de_voz_cifrado_y_el_dto_y_el_evento_lo_reflejan()
    {
        var w = await World.CreateAsync(factory);
        await using var member = await HubProbe.ConnectAsync(factory, w.Member);

        var response = await w.Admin.Post($"{w.Base}/channels", new { name = "secreto", type = "Voice", e2ee = true });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var created = await response.ReadAsync<ChannelResponse>();
        await Assert.That(created.E2ee).IsTrue();

        var evt = await member.WaitForAsync(ChatEvents.ChannelCreated, p => p.GetProperty("channel").GetProperty("id").GetGuid() == created.Id);
        await Assert.That(evt.GetProperty("channel").GetProperty("e2ee").GetBoolean()).IsTrue();

        var list = await (await w.Member.Get($"{w.Base}/channels")).ReadAsync<List<ChannelResponse>>();
        await Assert.That(list.Single(c => c.Id == created.Id).E2ee).IsTrue();
        await Assert.That(list.Single(c => c.Id == w.GeneralChannelId).E2ee).IsFalse();
    }

    [Test]
    public async Task Por_defecto_un_canal_no_es_e2ee()
    {
        var w = await World.CreateAsync(factory);
        await Assert.That((await w.CreateChannelAsync()).E2ee).IsFalse();
    }

    [Test]
    public async Task Un_canal_de_texto_no_admite_e2ee()
    {
        var w = await World.CreateAsync(factory);
        var create = await w.Owner.Post($"{w.Base}/channels", new { name = "texto", type = "Text", e2ee = true });
        await Assert.That(create.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await create.Content.ReadAsStringAsync()).Contains("e2ee");

        var update = await w.Owner.Patch($"{w.Base}/channels/{w.GeneralChannelId}", new { e2ee = true });
        await Assert.That(update.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await factory.WithDbAsync(db => db.Channels.Where(c => c.Id == w.GeneralChannelId).Select(c => c.E2ee).SingleAsync())).IsFalse();
    }

    [Test]
    public async Task Un_miembro_no_puede_crear_ni_cambiar_el_cifrado()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await Assert.That((await w.Member.Post($"{w.Base}/channels", new { name = "x", type = "Voice", e2ee = true })).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await w.Member.Patch($"{w.Base}/channels/{voice.Id}", new { e2ee = true })).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(await factory.WithDbAsync(db => db.Channels.Where(c => c.Id == voice.Id).Select(c => c.E2ee).SingleAsync())).IsFalse();
    }

    [Test]
    public async Task Cambiar_el_cifrado_con_gente_conectada_cierra_la_sala_y_avisa_a_los_demas()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        Rooms.Add(RoomOf(voice), w.Member.UserId);
        await Assert.That(await PostWebhookAsync(factory, Joined(voice.Id, w.Member.UserId))).IsEqualTo(HttpStatusCode.OK);
        await using var admin = await HubProbe.ConnectAsync(factory, w.Admin);

        var patch = await w.Owner.Patch($"{w.Base}/channels/{voice.Id}", new { e2ee = true });
        await Assert.That(patch.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await patch.ReadAsync<ChannelResponse>()).E2ee).IsTrue();

        await Assert.That(Rooms.Count("DeleteRoom", RoomOf(voice))).IsEqualTo(1);
        await Assert.That(Rooms.Rooms.ContainsKey(RoomOf(voice))).IsFalse();
        await admin.WaitForAsync(ChatEvents.ChannelUpdated, p => p.GetProperty("channel").GetProperty("e2ee").GetBoolean());
        // La sala queda vacía para el resto, aunque el canal siga existiendo.
        await admin.WaitForAsync(ChatEvents.VoiceStateChanged,
            p => p.GetProperty("channelId").GetGuid() == voice.Id && p.GetProperty("participants").GetArrayLength() == 0);
        await Assert.That(await factory.WithDbAsync(db => db.VoiceCleanups.AnyAsync(c => c.ChannelId == voice.Id))).IsFalse();

        // Volver a poner el mismo valor, o renombrar, no desconecta a nadie.
        Rooms.Add(RoomOf(voice), w.Member.UserId);
        await Assert.That((await w.Owner.Patch($"{w.Base}/channels/{voice.Id}", new { e2ee = true, name = "renombrado" })).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(Rooms.Count("DeleteRoom", RoomOf(voice))).IsEqualTo(1);

        // Apagarlo también cierra la sala.
        await Assert.That((await w.Owner.Patch($"{w.Base}/channels/{voice.Id}", new { e2ee = false })).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(Rooms.Count("DeleteRoom", RoomOf(voice))).IsEqualTo(2);
    }

    [Test]
    public async Task Si_livekit_esta_caido_el_cambio_se_guarda_y_la_sala_se_cierra_despues()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        Rooms.Add(RoomOf(voice), w.Member.UserId);
        Rooms.Fail = true;
        try
        {
            await Assert.That((await w.Owner.Patch($"{w.Base}/channels/{voice.Id}", new { e2ee = true })).StatusCode).IsEqualTo(HttpStatusCode.OK);
        }
        finally { Rooms.Fail = false; }

        // Sigue en la outbox, marcada como forzada, para que la reconciliación la reintente.
        var row = await factory.WithDbAsync(db => db.VoiceCleanups.SingleAsync(c => c.ChannelId == voice.Id));
        await Assert.That(row.Force).IsTrue();
        await Assert.That(row.UserId).IsNull();
    }

    [Test]
    public async Task El_token_informa_del_modo_actual_del_canal()
    {
        var w = await World.CreateAsync(factory);
        var plain = await w.CreateChannelAsync("normal");
        var secret = await (await w.Owner.Post($"{w.Base}/channels", new { name = "cifrado", type = "Voice", e2ee = true })).ReadAsync<ChannelResponse>();

        await Assert.That((await (await w.Member.Post(TokenUrl(w, plain.Id))).ReadAsync<VoiceToken>()).E2ee).IsFalse();
        await Assert.That((await (await w.Member.Post(TokenUrl(w, secret.Id))).ReadAsync<VoiceToken>()).E2ee).IsTrue();

        // Tras cambiar el modo, el siguiente token ya lo refleja (el cliente aborta si no es el que esperaba).
        await Assert.That((await w.Owner.Patch($"{w.Base}/channels/{plain.Id}", new { e2ee = true })).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await (await w.Member.Post(TokenUrl(w, plain.Id))).ReadAsync<VoiceToken>()).E2ee).IsTrue();
    }

    [Test]
    public async Task El_token_y_las_respuestas_no_llevan_ninguna_contrasena()
    {
        var w = await World.CreateAsync(factory);
        var shared = "ficticia-" + Guid.NewGuid().ToString("N");
        var voice = await (await w.Owner.Post($"{w.Base}/channels", new { name = "cifrado", type = "Voice", e2ee = true })).ReadAsync<ChannelResponse>();

        // El cliente no tiene dónde enviarla: aunque un cliente ajeno la mandara, no se guarda ni se devuelve.
        var tokenResponse = await w.Member.Post(TokenUrl(w, voice.Id), new { password = shared, e2eePassword = shared });
        await Assert.That(tokenResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var tokenBody = await tokenResponse.Content.ReadAsStringAsync();
        var token = System.Text.Json.JsonSerializer.Deserialize<VoiceToken>(tokenBody, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var payload = Payload(token.Token).ToString();
        var patch = await (await w.Owner.Patch($"{w.Base}/channels/{voice.Id}", new { name = "cifrado", e2ee = true, password = shared })).Content.ReadAsStringAsync();
        var list = await (await w.Member.Get($"{w.Base}/channels")).Content.ReadAsStringAsync();

        foreach (var text in new[] { tokenBody, payload, patch, list })
        {
            await Assert.That(text).DoesNotContain(shared);
            await Assert.That(text).DoesNotContain("password").IgnoringCase();
        }
        // El token no declara metadatos ni atributos del participante: ahí no viaja nada del cifrado.
        await Assert.That(Payload(token.Token).TryGetProperty("metadata", out _)).IsFalse();
        await Assert.That(Payload(token.Token).TryGetProperty("attributes", out _)).IsFalse();
        // La base de datos solo guarda el indicador.
        await Assert.That(await factory.WithDbAsync(db => db.Channels.Where(c => c.Id == voice.Id).Select(c => c.E2ee).SingleAsync())).IsTrue();
        await Assert.That(typeof(Channel).GetProperties().Select(p => p.Name).Where(n => n.Contains("E2ee", StringComparison.OrdinalIgnoreCase) || n.Contains("Pass", StringComparison.OrdinalIgnoreCase) || n.Contains("Key", StringComparison.OrdinalIgnoreCase))).IsEquivalentTo(["E2ee"], CollectionOrdering.Matching);
    }
}
