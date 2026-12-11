using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Channels;
using Nexora.Api.Messages;
using Nexora.Api.Moderation;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using TUnit.Assertions.Enums;
using Nexora.Api.Voice;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(ModerationTests))]
[ParallelGroup(Tandas.T1)]
public class ModerationTests(ApiFactory factory)
{
    private FakeLiveKitRooms Rooms => factory.FakeRooms!;
    private static string RoomOf(ChannelResponse c) => $"voice-{c.Id:N}";

    private async Task JoinVoiceAsync(World w, ChannelResponse voice, Who who, string sid = "PA_1")
    {
        var user = w.As(who).UserId;
        Rooms.Add(RoomOf(voice), user, sid);
        await Assert.That(await PostWebhookAsync(factory, Joined(voice.Id, user, sid))).IsEqualTo(HttpStatusCode.OK);
    }

    private static Task<HttpResponseMessage> Do(string action, World w, Session caller, Guid target) => action switch
    {
        "ban" => caller.Put($"{w.Base}/bans/{target}", new { }),
        "mute" => caller.Put($"{w.Base}/voice/mutes/{target}", new { }),
        "disconnect" => caller.Post($"{w.Base}/voice/{target}/disconnect"),
        "stop-screen" => caller.Post($"{w.Base}/voice/{target}/stop-screen"),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    private async Task<ModerationLogPage> LogAsync(World w, string query = "") =>
        await (await w.Owner.Get($"{w.Base}/moderation-log{query}")).ReadAsync<ModerationLogPage>();

    private Task<int> LogCountAsync(World w) =>
        factory.WithDbAsync(db => db.ModerationActions.CountAsync(a => a.ServerId == w.ServerId));

    private async Task<List<VoiceParticipant>> ParticipantsAsync(World w, ChannelResponse voice) =>
        (await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>())
            .Single(s => s.ChannelId == voice.Id).Participants.ToList();

    private static string[] SourcesOf(VoiceToken token) =>
        [.. Payload(token.Token).GetProperty("video").GetProperty("canPublishSources").EnumerateArray().Select(x => x.GetString()!)];

    public static IEnumerable<Func<(string Action, Who Caller, Who Target, HttpStatusCode Status)>> Hierarchy()
    {
        (Who Caller, Who Target, HttpStatusCode Status)[] matrix =
        [
            (Who.Owner, Who.Admin, HttpStatusCode.NoContent), (Who.Owner, Who.Member, HttpStatusCode.NoContent),
            (Who.Admin, Who.Member, HttpStatusCode.NoContent), (Who.Admin, Who.Owner, HttpStatusCode.Forbidden),
            (Who.Member, Who.Owner, HttpStatusCode.Forbidden), (Who.Member, Who.Admin, HttpStatusCode.Forbidden),
            (Who.Member, Who.Member, HttpStatusCode.Forbidden), (Who.Owner, Who.Owner, HttpStatusCode.BadRequest),
            (Who.Admin, Who.Admin, HttpStatusCode.BadRequest), (Who.Outsider, Who.Member, HttpStatusCode.NotFound),
        ];
        foreach (var action in new[] { "ban", "mute", "disconnect", "stop-screen" })
            foreach (var (caller, target, status) in matrix)
                yield return () => (action, caller, target, status);
    }

    [Test]
    [MethodDataSource(nameof(Hierarchy))]
    public async Task La_jerarquia_se_respeta_en_cada_accion(string action, Who caller, Who target, HttpStatusCode expected)
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await JoinVoiceAsync(w, voice, target);

        await Assert.That((await Do(action, w, w.As(caller), w.As(target).UserId)).StatusCode).IsEqualTo(expected);

        // Lo rechazado no deja rastro: ni registro ni veto ni silencio.
        if (expected != HttpStatusCode.NoContent)
        {
            await Assert.That(await LogCountAsync(w)).IsEqualTo(0);
            await Assert.That(await factory.WithDbAsync(db => db.ServerBans.AnyAsync(b => b.ServerId == w.ServerId))).IsFalse();
            await Assert.That(await factory.WithDbAsync(db => db.VoiceMutes.AnyAsync(m => m.ServerId == w.ServerId))).IsFalse();
            await Assert.That(Rooms.Count("RemoveParticipant", RoomOf(voice))).IsEqualTo(0);
            await Assert.That(Rooms.Count("UpdateParticipant", RoomOf(voice))).IsEqualTo(0);
        }
        else await Assert.That(await LogCountAsync(w)).IsEqualTo(1);
    }

    [Test]
    [Arguments("ban")]
    [Arguments("mute")]
    [Arguments("disconnect")]
    [Arguments("stop-screen")]
    public async Task Un_admin_no_modera_a_otro_admin(string action)
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var otherAdmin = await factory.CreateUserAsync("Otro admin");
        await factory.AddMemberAsync(w.ServerId, otherAdmin, Nexora.Api.Servers.ServerRole.Admin);
        Rooms.Add(RoomOf(voice), otherAdmin.UserId);
        await PostWebhookAsync(factory, Joined(voice.Id, otherAdmin.UserId));

        await Assert.That((await Do(action, w, w.Admin, otherAdmin.UserId)).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await Do(action, w, w.Owner, otherAdmin.UserId)).StatusCode).IsEqualTo(HttpStatusCode.NoContent); // el Owner sí
    }

    [Test]
    public async Task Las_rutas_de_moderacion_exigen_sesion_y_los_miembros_no_ven_listas()
    {
        var w = await World.CreateAsync(factory);
        using var anonymous = factory.CreateAnonymous();
        await Assert.That((await anonymous.GetAsync($"{w.Base}/bans")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((await anonymous.GetAsync($"{w.Base}/moderation-log")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        foreach (var (who, status) in new[] { (Who.Member, HttpStatusCode.Forbidden), (Who.Outsider, HttpStatusCode.NotFound), (Who.Admin, HttpStatusCode.OK) })
        {
            await Assert.That((await w.As(who).Get($"{w.Base}/bans")).StatusCode).IsEqualTo(status);
            await Assert.That((await w.As(who).Get($"{w.Base}/moderation-log")).StatusCode).IsEqualTo(status);
        }
    }

    // ---------- Veto ----------

    [Test]
    public async Task Vetar_a_un_miembro_lo_expulsa_como_la_expulsion_y_avisa_con_el_indicador_de_veto()
    {
        var w = await World.CreateAsync(factory);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");
        await JoinVoiceAsync(w, a, Who.Member);
        await using var member = await HubProbe.ConnectAsync(factory, w.Member);
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);
        var id = w.Member.UserId.ToString();

        await Assert.That((await w.Admin.Put($"{w.Base}/bans/{w.Member.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        // El vetado lo sabe (banned = true); el resto del grupo recibe el MemberLeft normal.
        var own = await member.WaitForAsync(ChatEvents.MemberLeft);
        await Assert.That(own.GetProperty("userId").GetGuid()).IsEqualTo(w.Member.UserId);
        await Assert.That(own.GetProperty("banned").GetBoolean()).IsTrue();
        var others = await owner.WaitForAsync(ChatEvents.MemberLeft);
        await Assert.That(others.GetProperty("banned").GetBoolean()).IsFalse();

        // Misma lógica que Kick: sin membresía, revocación anotada y fuera de todas las salas.
        await Assert.That((await w.Member.Get(w.Base)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(await factory.WithDbAsync(db => db.MembershipRevocations.AnyAsync(r => r.ServerId == w.ServerId && r.UserId == w.Member.UserId))).IsTrue();
        await Assert.That(Rooms.Count("RemoveParticipant", RoomOf(a), id)).IsEqualTo(1);
        await Assert.That(Rooms.Count("RemoveParticipant", RoomOf(b), id)).IsEqualTo(1);
        await Assert.That(await factory.WithDbAsync(db => db.VoiceCleanups.CountAsync(c => c.ServerId == w.ServerId))).IsEqualTo(0);

        var bans = await (await w.Owner.Get($"{w.Base}/bans")).ReadAsync<List<BanResponse>>();
        var ban = await Assert.That(bans).HasSingleItem();
        await Assert.That((ban.UserId, ban.DisplayName)).IsEqualTo((w.Member.UserId, "Miembro"));
        var entry = await Assert.That((await LogAsync(w)).Items).HasSingleItem();
        await Assert.That((entry.Action, entry.ActorId, entry.TargetUserId)).IsEqualTo((ModerationActionType.Ban, w.Admin.UserId, w.Member.UserId));
        await Assert.That((entry.ActorName, entry.TargetName)).IsEqualTo(("Admin", "Miembro"));
    }

    [Test]
    public async Task La_expulsion_normal_sigue_avisando_sin_veto_y_queda_registrada()
    {
        var w = await World.CreateAsync(factory);
        await using var member = await HubProbe.ConnectAsync(factory, w.Member);

        await Assert.That((await w.Admin.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await member.WaitForAsync(ChatEvents.MemberLeft)).GetProperty("banned").GetBoolean()).IsFalse();
        var kick = await Assert.That((await LogAsync(w)).Items).HasSingleItem();
        await Assert.That(kick.Action).IsEqualTo(ModerationActionType.Kick);
        await Assert.That(await (await w.Owner.Get($"{w.Base}/bans")).ReadAsync<List<BanResponse>>()).IsEmpty();
    }

    [Test]
    public async Task Vetar_es_idempotente_y_valida_al_usuario()
    {
        var w = await World.CreateAsync(factory);
        var url = $"{w.Base}/bans/{w.Member.UserId}";
        await Assert.That((await w.Owner.Put(url, new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Owner.Put(url, new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await (await w.Owner.Get($"{w.Base}/bans")).ReadAsync<List<BanResponse>>()).HasSingleItem();
        await Assert.That(await LogCountAsync(w)).IsEqualTo(1); // la repetición no vuelve a registrarse

        await Assert.That((await w.Owner.Put($"{w.Base}/bans/{Guid.NewGuid()}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Owner.Put($"{w.Base}/bans/{w.Owner.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Admin.Put($"{w.Base}/bans/{w.Admin.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task El_veto_impide_aceptar_la_invitacion_sin_consumir_un_uso_y_levantarlo_permite_volver()
    {
        var w = await World.CreateAsync(factory);
        var invite = await w.CreateInviteAsync(new { maxUses = 5 });
        await Assert.That((await w.Owner.Put($"{w.Base}/bans/{w.Member.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        var usesBefore = await factory.WithDbAsync(db => db.Invites.Where(i => i.Id == invite.Id).Select(i => i.Uses).SingleAsync());
        await Assert.That((await w.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(await factory.WithDbAsync(db => db.Invites.Where(i => i.Id == invite.Id).Select(i => i.Uses).SingleAsync())).IsEqualTo(usesBefore);
        await Assert.That((await w.Member.Get(w.Base)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        // Levantar el veto NO lo vuelve a meter en el servidor; solo le deja usar una invitación.
        await Assert.That((await w.Admin.Delete($"{w.Base}/bans/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Member.Get(w.Base)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await w.Member.Get(w.Base)).StatusCode).IsEqualTo(HttpStatusCode.OK);

        // Idempotente y registrado una sola vez.
        await Assert.That((await w.Admin.Delete($"{w.Base}/bans/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await LogAsync(w)).Items.Select(i => i.Action).ToArray()).IsEquivalentTo([ModerationActionType.Unban, ModerationActionType.Ban], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Se_puede_vetar_a_quien_no_es_miembro_y_levantar_el_veto_exige_ser_moderador()
    {
        var w = await World.CreateAsync(factory);
        var invite = await w.CreateInviteAsync();
        await Assert.That((await w.Admin.Put($"{w.Base}/bans/{w.Outsider.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);

        await Assert.That((await w.Member.Delete($"{w.Base}/bans/{w.Outsider.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await w.Outsider.Delete($"{w.Base}/bans/{w.Outsider.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(await (await w.Owner.Get($"{w.Base}/bans")).ReadAsync<List<BanResponse>>()).HasSingleItem();
        await Assert.That((await w.Owner.Delete($"{w.Base}/bans/{w.Outsider.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await (await w.Owner.Get($"{w.Base}/bans")).ReadAsync<List<BanResponse>>()).IsEmpty();
    }

    [Test]
    public async Task El_veto_es_de_un_servidor_y_la_lista_no_expone_datos_de_mas()
    {
        var w = await World.CreateAsync(factory);
        var other = await World.CreateAsync(factory);
        await factory.AddMemberAsync(other.ServerId, w.Outsider, Nexora.Api.Servers.ServerRole.Member);
        await Assert.That((await w.Owner.Put($"{w.Base}/bans/{w.Outsider.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        await Assert.That((await w.Outsider.Get(other.Base)).StatusCode).IsEqualTo(HttpStatusCode.OK); // sigue en el otro servidor
        await Assert.That(await (await other.Owner.Get($"{other.Base}/bans")).ReadAsync<List<BanResponse>>()).IsEmpty();
        var raw = await (await w.Owner.Get($"{w.Base}/bans")).Content.ReadAsStringAsync();
        await Assert.That(raw).DoesNotContain(w.Outsider.Email);
        await Assert.That(raw).DoesNotContain("bannedBy").IgnoringCase();
    }

    // ---------- Mensajes ajenos ----------

    [Test]
    public async Task Borrar_el_mensaje_de_otro_se_registra_y_borrar_el_propio_no()
    {
        var w = await World.CreateAsync(factory);
        const string texto = "contenido-que-no-debe-aparecer-en-el-registro";
        var url = $"{w.Base}/channels/{w.GeneralChannelId}/messages";
        var own = await (await w.Member.Post(url, new { content = texto })).ReadAsync<MessageDto>();
        var foreign = await (await w.Member.Post(url, new { content = texto })).ReadAsync<MessageDto>();
        var byAdmin = await (await w.Admin.Post(url, new { content = texto })).ReadAsync<MessageDto>();

        await Assert.That((await w.Member.Delete($"{url}/{own.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Admin.Delete($"{url}/{byAdmin.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await LogCountAsync(w)).IsEqualTo(0); // borrados por su autor: no es moderación

        await Assert.That((await w.Member.Delete($"{url}/{byAdmin.Id}")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await w.Admin.Delete($"{url}/{foreign.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Admin.Delete($"{url}/{foreign.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent); // repetir no duplica

        var entry = await Assert.That((await LogAsync(w)).Items).HasSingleItem();
        await Assert.That(entry.Action).IsEqualTo(ModerationActionType.DeleteMessage);
        await Assert.That((entry.ActorId, entry.TargetUserId, entry.MessageId, entry.ChannelId)).IsEqualTo((w.Admin.UserId, w.Member.UserId, foreign.Id, w.GeneralChannelId));
        await Assert.That(await (await w.Owner.Get($"{w.Base}/moderation-log")).Content.ReadAsStringAsync()).DoesNotContain(texto);
    }

    // ---------- Silencio de servidor ----------

    [Test]
    public async Task Silenciar_en_vivo_quita_el_microfono_en_livekit_lo_muestra_en_el_estado_y_sobrevive_a_reconectar()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var room = RoomOf(voice);
        var id = w.Member.UserId.ToString();
        await JoinVoiceAsync(w, voice, Who.Member, "PA_1");
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);

        await Assert.That((await w.Admin.Put($"{w.Base}/voice/mutes/{w.Member.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        await Assert.That(Rooms.Count("UpdateParticipant", room, id, "microphone=False;screen=null")).IsEqualTo(1);
        await Assert.That(Rooms.Rooms[room].Single().MicrophoneAllowed).IsFalse();
        var evt = await owner.WaitForAsync(ChatEvents.VoiceStateChanged, p => Channel(voice.Id)(p)
            && p.GetProperty("participants")[0].GetProperty("serverMuted").GetBoolean());
        await Assert.That(evt.GetProperty("participants")[0].GetProperty("selfMute").GetBoolean()).IsFalse(); // es independiente del silencio propio
        await Assert.That((await ParticipantsAsync(w, voice)).Single().ServerMuted).IsTrue();

        // Reconecta (nueva sesión): el silencio viene de la tabla, no del documento de Redis que se reinicia.
        await PostWebhookAsync(factory, Left(voice.Id, w.Member.UserId, "PA_1"));
        await Assert.That(await ParticipantsAsync(w, voice)).IsEmpty();
        var token = await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>();
        await Assert.That(SourcesOf(token)).IsEquivalentTo(["screen_share", "screen_share_audio"], CollectionOrdering.Matching);
        Rooms.Rooms[room].Clear();
        await JoinVoiceAsync(w, voice, Who.Member, "PA_2");
        await Assert.That((await ParticipantsAsync(w, voice)).Single().ServerMuted).IsTrue();
        await Assert.That(Rooms.Count("UpdateParticipant", room, id, "microphone=False;screen=null")).IsEqualTo(2); // el de antes + el del webhook

        // Quitar el silencio restaura el permiso en vivo, el estado y los tokens nuevos.
        await Assert.That((await w.Owner.Delete($"{w.Base}/voice/mutes/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(Rooms.Count("UpdateParticipant", room, id, "microphone=True;screen=null")).IsEqualTo(1);
        await Assert.That(Rooms.Rooms[room].Single().MicrophoneAllowed).IsTrue();
        await Assert.That((await ParticipantsAsync(w, voice)).Single().ServerMuted).IsFalse();
        token = await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>();
        await Assert.That(SourcesOf(token)).IsEquivalentTo(["microphone", "screen_share", "screen_share_audio"], CollectionOrdering.Matching);

        await Assert.That((await LogAsync(w)).Items.Select(i => i.Action).ToArray()).IsEquivalentTo([ModerationActionType.VoiceUnmute, ModerationActionType.VoiceMute], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Un_silencio_puesto_antes_de_conectar_se_aplica_en_el_webhook_de_entrada()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var room = RoomOf(voice);
        var id = w.Member.UserId.ToString();

        await Assert.That((await w.Owner.Put($"{w.Base}/voice/mutes/{w.Member.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(Rooms.Count("UpdateParticipant", room)).IsEqualTo(0); // no estaba conectado: nada que aplicar en vivo

        // Entra con un token emitido ANTES del silencio (permiso de micrófono incluido): el webhook se lo quita.
        await JoinVoiceAsync(w, voice, Who.Member);
        await Assert.That(Rooms.Count("UpdateParticipant", room, id, "microphone=False;screen=null")).IsEqualTo(1);
        await Assert.That((await ParticipantsAsync(w, voice)).Single().ServerMuted).IsTrue();

        // PUT repetido: idempotente (un solo registro) y vuelve a aplicarse en vivo.
        await Assert.That((await w.Owner.Put($"{w.Base}/voice/mutes/{w.Member.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await LogCountAsync(w)).IsEqualTo(1);
        await Assert.That(Rooms.Count("UpdateParticipant", room, id, "microphone=False;screen=null")).IsEqualTo(2);
    }

    [Test]
    public async Task Silenciar_exige_miembro_y_quitar_el_silencio_es_idempotente()
    {
        var w = await World.CreateAsync(factory);
        await Assert.That((await w.Owner.Put($"{w.Base}/voice/mutes/{w.Outsider.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Owner.Put($"{w.Base}/voice/mutes/{Guid.NewGuid()}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Owner.Delete($"{w.Base}/voice/mutes/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Owner.Delete($"{w.Base}/voice/mutes/{w.Owner.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await LogCountAsync(w)).IsEqualTo(0);
    }

    // ---------- Desconectar y cortar pantalla ----------

    [Test]
    public async Task Desconectar_saca_de_las_salas_por_la_outbox_sin_expulsar_del_servidor()
    {
        var w = await World.CreateAsync(factory);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");
        await JoinVoiceAsync(w, a, Who.Member);
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);
        var id = w.Member.UserId.ToString();

        await Assert.That((await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/disconnect")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(Rooms.Count("RemoveParticipant", RoomOf(a), id)).IsEqualTo(1);
        await Assert.That(Rooms.Count("RemoveParticipant", RoomOf(b), id)).IsEqualTo(1);
        await Assert.That(await factory.WithDbAsync(db => db.VoiceCleanups.CountAsync(c => c.ServerId == w.ServerId))).IsEqualTo(0);
        await Assert.That(await ParticipantsAsync(w, a)).IsEmpty();
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(a.Id));

        // Sigue siendo miembro y puede volver a entrar.
        await Assert.That((await w.Member.Get(w.Base)).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await w.Member.Post(TokenUrl(w, a.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK);
        var disconnect = await Assert.That((await LogAsync(w)).Items).HasSingleItem();
        await Assert.That(disconnect.Action).IsEqualTo(ModerationActionType.VoiceDisconnect);

        // Quien no está en voz: 409 y sin registro.
        await Assert.That((await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/disconnect")).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That((await w.Admin.Post($"{w.Base}/voice/{w.Outsider.UserId}/disconnect")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(await LogCountAsync(w)).IsEqualTo(1);
    }

    [Test]
    public async Task Cortar_pantalla_quita_los_permisos_de_pantalla_en_vivo_y_se_registra()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await JoinVoiceAsync(w, voice, Who.Member);

        await Assert.That((await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/stop-screen")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(Rooms.Count("UpdateParticipant", RoomOf(voice), w.Member.UserId.ToString(), "microphone=null;screen=False")).IsEqualTo(1);
        await Assert.That(Rooms.Rooms[RoomOf(voice)].Single().MicrophoneAllowed).IsTrue(); // el micrófono no se toca

        // Hasta que pida otro token: el nuevo vuelve a incluir la pantalla.
        var token = await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>();
        await Assert.That(SourcesOf(token)).Contains("screen_share");
        var stopScreen = await Assert.That((await LogAsync(w)).Items).HasSingleItem();
        await Assert.That(stopScreen.Action).IsEqualTo(ModerationActionType.VoiceStopScreen);

        // Quien no está en voz: 409.
        var empty = await World.CreateAsync(factory);
        await Assert.That((await empty.Admin.Post($"{empty.Base}/voice/{empty.Member.UserId}/stop-screen")).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(await LogCountAsync(empty)).IsEqualTo(0);
    }

    // ---------- Registro ----------

    [Test]
    public async Task El_registro_anota_cada_accion_pagina_por_cursor_y_se_borra_con_el_servidor()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var member = w.Member.UserId;
        await JoinVoiceAsync(w, voice, Who.Member);
        var url = $"{w.Base}/channels/{w.GeneralChannelId}/messages";
        var message = await (await w.Member.Post(url, new { content = "hola" })).ReadAsync<MessageDto>();

        await Assert.That((await w.Admin.Delete($"{url}/{message.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Admin.Put($"{w.Base}/voice/mutes/{member}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Admin.Delete($"{w.Base}/voice/mutes/{member}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Admin.Post($"{w.Base}/voice/{member}/stop-screen")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Admin.Post($"{w.Base}/voice/{member}/disconnect")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Admin.Put($"{w.Base}/bans/{member}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Admin.Delete($"{w.Base}/bans/{member}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        var invite = await w.CreateInviteAsync();
        await Assert.That((await w.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await w.Admin.Delete($"{w.Base}/members/{member}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        var all = await LogAsync(w);
        await Assert.That(all.HasMore).IsFalse();
        await Assert.That(all.Items.Select(i => i.Action).ToArray()).IsEquivalentTo(
            [ModerationActionType.Kick, ModerationActionType.Unban, ModerationActionType.Ban, ModerationActionType.VoiceDisconnect,
             ModerationActionType.VoiceStopScreen, ModerationActionType.VoiceUnmute, ModerationActionType.VoiceMute, ModerationActionType.DeleteMessage],
            CollectionOrdering.Matching); // de la más nueva a la más antigua
        foreach (var item in all.Items)
            await Assert.That((item.ActorName, item.TargetName)).IsEqualTo(("Admin", "Miembro"));

        // Paginación por cursor (Id de la última entrada de la página).
        var first = await LogAsync(w, "?limit=3");
        await Assert.That(first.Items.Count).IsEqualTo(3);
        await Assert.That(first.HasMore).IsTrue();
        var second = await LogAsync(w, $"?limit=3&before={first.Items[^1].Id}");
        var third = await LogAsync(w, $"?limit=3&before={second.Items[^1].Id}");
        await Assert.That(first.Items.Concat(second.Items).Concat(third.Items).Select(i => i.Id)).IsEquivalentTo(all.Items.Select(i => i.Id), CollectionOrdering.Matching);
        await Assert.That(third.Items.Count).IsEqualTo(2);
        await Assert.That(third.HasMore).IsFalse();
        await Assert.That((await w.Owner.Get($"{w.Base}/moderation-log?limit=0")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Owner.Get($"{w.Base}/moderation-log?limit=101")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        // Aislado por servidor y en cascada con él.
        var other = await World.CreateAsync(factory);
        await Assert.That((await LogAsync(other)).Items).IsEmpty();
        await Assert.That((await w.Owner.Delete(w.Base)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await LogCountAsync(w)).IsEqualTo(0);
        await Assert.That(await factory.WithDbAsync(db => db.ServerBans.AnyAsync(b => b.ServerId == w.ServerId))).IsFalse();
        await Assert.That(await factory.WithDbAsync(db => db.VoiceMutes.AnyAsync(m => m.ServerId == w.ServerId))).IsFalse();
    }
}

/// <summary>Con LiveKit caído: lo persistido manda y se reaplica solo.</summary>
[NotInParallel(nameof(ModerationLiveKitFailureTests))]
public class ModerationLiveKitFailureTests
{
    [Test]
    public async Task Con_livekit_caido_el_silencio_se_conserva_y_la_reconciliacion_lo_aplica()
    {
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        var rooms = f.FakeRooms!;
        var w = await World.CreateAsync(f);
        var voice = await w.CreateChannelAsync();
        var room = $"voice-{voice.Id:N}";
        rooms.Add(room, w.Member.UserId);
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));

        rooms.Fail = true;
        await Assert.That((await w.Owner.Put($"{w.Base}/voice/mutes/{w.Member.UserId}", new { })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(rooms.Count("UpdateParticipant", room) >= 1).IsTrue();
        await Assert.That(rooms.Rooms[room].Single().MicrophoneAllowed).IsTrue(); // LiveKit no lo aplicó...
        await Assert.That(await f.WithDbAsync(db => db.VoiceMutes.AnyAsync(m => m.UserId == w.Member.UserId))).IsTrue(); // ...pero el silencio está guardado
        var shown = (await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>()).Single(s => s.ChannelId == voice.Id);
        await Assert.That(shown.Participants.Single().ServerMuted).IsTrue();

        rooms.Fail = false;
        await f.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        await Assert.That(rooms.Rooms[room].Single().MicrophoneAllowed).IsFalse();
    }

    [Test]
    public async Task Con_livekit_caido_desconectar_queda_pendiente_y_se_aplica_aunque_siga_siendo_miembro()
    {
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        var rooms = f.FakeRooms!;
        var w = await World.CreateAsync(f);
        var voice = await w.CreateChannelAsync();
        var room = $"voice-{voice.Id:N}";
        rooms.Add(room, w.Member.UserId);
        await Assert.That((await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.OK); // su último token es de este canal
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));

        rooms.Fail = true;
        await Assert.That((await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/disconnect")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await f.WithDbAsync(db => db.VoiceCleanups.CountAsync())).IsEqualTo(1);

        rooms.Fail = false;
        await f.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        await Assert.That(await f.WithDbAsync(db => db.VoiceCleanups.CountAsync())).IsEqualTo(0);
        await Assert.That(rooms.Rooms[room]).IsEmpty();
    }

    [Test]
    public async Task Con_livekit_caido_cortar_pantalla_informa_del_fallo_y_no_registra()
    {
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        var rooms = f.FakeRooms!;
        var w = await World.CreateAsync(f);
        var voice = await w.CreateChannelAsync();
        rooms.Add($"voice-{voice.Id:N}", w.Member.UserId);
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));

        rooms.Fail = true;
        await Assert.That((await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/stop-screen")).StatusCode).IsEqualTo(HttpStatusCode.BadGateway);
        await Assert.That(await f.WithDbAsync(db => db.ModerationActions.CountAsync())).IsEqualTo(0);
    }
}
