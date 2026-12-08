using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Channels;
using Nexora.Api.Messages;
using Nexora.Api.Moderation;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using Nexora.Api.Voice;
using static Nexora.Api.Tests.Support.VoiceTestKit;

namespace Nexora.Api.Tests;

public class ModerationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private FakeLiveKitRooms Rooms => factory.FakeRooms!;
    private static string RoomOf(ChannelResponse c) => $"voice-{c.Id:N}";

    private async Task JoinVoiceAsync(World w, ChannelResponse voice, Who who, string sid = "PA_1")
    {
        var user = w.As(who).UserId;
        Rooms.Add(RoomOf(voice), user, sid);
        Assert.Equal(HttpStatusCode.OK, await PostWebhookAsync(factory, Joined(voice.Id, user, sid)));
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

    public static IEnumerable<object[]> Hierarchy()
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
                yield return [action, caller, target, status];
    }

    [Theory]
    [MemberData(nameof(Hierarchy))]
    public async Task La_jerarquia_se_respeta_en_cada_accion(string action, Who caller, Who target, HttpStatusCode expected)
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await JoinVoiceAsync(w, voice, target);

        Assert.Equal(expected, (await Do(action, w, w.As(caller), w.As(target).UserId)).StatusCode);

        // Lo rechazado no deja rastro: ni registro ni veto ni silencio.
        if (expected != HttpStatusCode.NoContent)
        {
            Assert.Equal(0, await LogCountAsync(w));
            Assert.False(await factory.WithDbAsync(db => db.ServerBans.AnyAsync(b => b.ServerId == w.ServerId)));
            Assert.False(await factory.WithDbAsync(db => db.VoiceMutes.AnyAsync(m => m.ServerId == w.ServerId)));
            Assert.Equal(0, Rooms.Count("RemoveParticipant", RoomOf(voice)));
            Assert.Equal(0, Rooms.Count("UpdateParticipant", RoomOf(voice)));
        }
        else Assert.Equal(1, await LogCountAsync(w));
    }

    [Theory]
    [InlineData("ban")]
    [InlineData("mute")]
    [InlineData("disconnect")]
    [InlineData("stop-screen")]
    public async Task Un_admin_no_modera_a_otro_admin(string action)
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var otherAdmin = await factory.CreateUserAsync("Otro admin");
        await factory.AddMemberAsync(w.ServerId, otherAdmin, Nexora.Api.Servers.ServerRole.Admin);
        Rooms.Add(RoomOf(voice), otherAdmin.UserId);
        await PostWebhookAsync(factory, Joined(voice.Id, otherAdmin.UserId));

        Assert.Equal(HttpStatusCode.Forbidden, (await Do(action, w, w.Admin, otherAdmin.UserId)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Do(action, w, w.Owner, otherAdmin.UserId)).StatusCode); // el Owner sí
    }

    [Fact]
    public async Task Las_rutas_de_moderacion_exigen_sesion_y_los_miembros_no_ven_listas()
    {
        var w = await World.CreateAsync(factory);
        using var anonymous = factory.CreateAnonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{w.Base}/bans")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{w.Base}/moderation-log")).StatusCode);
        foreach (var (who, status) in new[] { (Who.Member, HttpStatusCode.Forbidden), (Who.Outsider, HttpStatusCode.NotFound), (Who.Admin, HttpStatusCode.OK) })
        {
            Assert.Equal(status, (await w.As(who).Get($"{w.Base}/bans")).StatusCode);
            Assert.Equal(status, (await w.As(who).Get($"{w.Base}/moderation-log")).StatusCode);
        }
    }

    // ---------- Veto ----------

    [Fact]
    public async Task Vetar_a_un_miembro_lo_expulsa_como_la_expulsion_y_avisa_con_el_indicador_de_veto()
    {
        var w = await World.CreateAsync(factory);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");
        await JoinVoiceAsync(w, a, Who.Member);
        await using var member = await HubProbe.ConnectAsync(factory, w.Member);
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);
        var id = w.Member.UserId.ToString();

        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Put($"{w.Base}/bans/{w.Member.UserId}", new { })).StatusCode);

        // El vetado lo sabe (banned = true); el resto del grupo recibe el MemberLeft normal.
        var own = await member.WaitForAsync(ChatEvents.MemberLeft);
        Assert.Equal(w.Member.UserId, own.GetProperty("userId").GetGuid());
        Assert.True(own.GetProperty("banned").GetBoolean());
        var others = await owner.WaitForAsync(ChatEvents.MemberLeft);
        Assert.False(others.GetProperty("banned").GetBoolean());

        // Misma lógica que Kick: sin membresía, revocación anotada y fuera de todas las salas.
        Assert.Equal(HttpStatusCode.NotFound, (await w.Member.Get(w.Base)).StatusCode);
        Assert.True(await factory.WithDbAsync(db => db.MembershipRevocations.AnyAsync(r => r.ServerId == w.ServerId && r.UserId == w.Member.UserId)));
        Assert.Equal(1, Rooms.Count("RemoveParticipant", RoomOf(a), id));
        Assert.Equal(1, Rooms.Count("RemoveParticipant", RoomOf(b), id));
        Assert.Equal(0, await factory.WithDbAsync(db => db.VoiceCleanups.CountAsync(c => c.ServerId == w.ServerId)));

        var bans = await (await w.Owner.Get($"{w.Base}/bans")).ReadAsync<List<BanResponse>>();
        var ban = Assert.Single(bans);
        Assert.Equal((w.Member.UserId, "Miembro"), (ban.UserId, ban.DisplayName));
        var entry = Assert.Single((await LogAsync(w)).Items);
        Assert.Equal((ModerationActionType.Ban, w.Admin.UserId, w.Member.UserId), (entry.Action, entry.ActorId, entry.TargetUserId));
        Assert.Equal(("Admin", "Miembro"), (entry.ActorName, entry.TargetName));
    }

    [Fact]
    public async Task La_expulsion_normal_sigue_avisando_sin_veto_y_queda_registrada()
    {
        var w = await World.CreateAsync(factory);
        await using var member = await HubProbe.ConnectAsync(factory, w.Member);

        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode);
        Assert.False((await member.WaitForAsync(ChatEvents.MemberLeft)).GetProperty("banned").GetBoolean());
        Assert.Equal(ModerationActionType.Kick, Assert.Single((await LogAsync(w)).Items).Action);
        Assert.Empty(await (await w.Owner.Get($"{w.Base}/bans")).ReadAsync<List<BanResponse>>());
    }

    [Fact]
    public async Task Vetar_es_idempotente_y_valida_al_usuario()
    {
        var w = await World.CreateAsync(factory);
        var url = $"{w.Base}/bans/{w.Member.UserId}";
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Put(url, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Put(url, new { })).StatusCode);
        Assert.Single(await (await w.Owner.Get($"{w.Base}/bans")).ReadAsync<List<BanResponse>>());
        Assert.Equal(1, await LogCountAsync(w)); // la repetición no vuelve a registrarse

        Assert.Equal(HttpStatusCode.NotFound, (await w.Owner.Put($"{w.Base}/bans/{Guid.NewGuid()}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Put($"{w.Base}/bans/{w.Owner.UserId}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Admin.Put($"{w.Base}/bans/{w.Admin.UserId}", new { })).StatusCode);
    }

    [Fact]
    public async Task El_veto_impide_aceptar_la_invitacion_sin_consumir_un_uso_y_levantarlo_permite_volver()
    {
        var w = await World.CreateAsync(factory);
        var invite = await w.CreateInviteAsync(new { maxUses = 5 });
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Put($"{w.Base}/bans/{w.Member.UserId}", new { })).StatusCode);

        var usesBefore = await factory.WithDbAsync(db => db.Invites.Where(i => i.Id == invite.Id).Select(i => i.Uses).SingleAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode);
        Assert.Equal(usesBefore, await factory.WithDbAsync(db => db.Invites.Where(i => i.Id == invite.Id).Select(i => i.Uses).SingleAsync()));
        Assert.Equal(HttpStatusCode.NotFound, (await w.Member.Get(w.Base)).StatusCode);

        // Levantar el veto NO lo vuelve a meter en el servidor; solo le deja usar una invitación.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{w.Base}/bans/{w.Member.UserId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Member.Get(w.Base)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Get(w.Base)).StatusCode);

        // Idempotente y registrado una sola vez.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{w.Base}/bans/{w.Member.UserId}")).StatusCode);
        Assert.Equal([ModerationActionType.Unban, ModerationActionType.Ban], (await LogAsync(w)).Items.Select(i => i.Action).ToArray());
    }

    [Fact]
    public async Task Se_puede_vetar_a_quien_no_es_miembro_y_levantar_el_veto_exige_ser_moderador()
    {
        var w = await World.CreateAsync(factory);
        var invite = await w.CreateInviteAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Put($"{w.Base}/bans/{w.Outsider.UserId}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await w.Member.Delete($"{w.Base}/bans/{w.Outsider.UserId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Outsider.Delete($"{w.Base}/bans/{w.Outsider.UserId}")).StatusCode);
        Assert.Single(await (await w.Owner.Get($"{w.Base}/bans")).ReadAsync<List<BanResponse>>());
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Delete($"{w.Base}/bans/{w.Outsider.UserId}")).StatusCode);
        Assert.Empty(await (await w.Owner.Get($"{w.Base}/bans")).ReadAsync<List<BanResponse>>());
    }

    [Fact]
    public async Task El_veto_es_de_un_servidor_y_la_lista_no_expone_datos_de_mas()
    {
        var w = await World.CreateAsync(factory);
        var other = await World.CreateAsync(factory);
        await factory.AddMemberAsync(other.ServerId, w.Outsider, Nexora.Api.Servers.ServerRole.Member);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Put($"{w.Base}/bans/{w.Outsider.UserId}", new { })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await w.Outsider.Get(other.Base)).StatusCode); // sigue en el otro servidor
        Assert.Empty(await (await other.Owner.Get($"{other.Base}/bans")).ReadAsync<List<BanResponse>>());
        var raw = await (await w.Owner.Get($"{w.Base}/bans")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(w.Outsider.Email, raw);
        Assert.DoesNotContain("bannedBy", raw, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- Mensajes ajenos ----------

    [Fact]
    public async Task Borrar_el_mensaje_de_otro_se_registra_y_borrar_el_propio_no()
    {
        var w = await World.CreateAsync(factory);
        const string texto = "contenido-que-no-debe-aparecer-en-el-registro";
        var url = $"{w.Base}/channels/{w.GeneralChannelId}/messages";
        var own = await (await w.Member.Post(url, new { content = texto })).ReadAsync<MessageDto>();
        var foreign = await (await w.Member.Post(url, new { content = texto })).ReadAsync<MessageDto>();
        var byAdmin = await (await w.Admin.Post(url, new { content = texto })).ReadAsync<MessageDto>();

        Assert.Equal(HttpStatusCode.NoContent, (await w.Member.Delete($"{url}/{own.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{url}/{byAdmin.Id}")).StatusCode);
        Assert.Equal(0, await LogCountAsync(w)); // borrados por su autor: no es moderación

        Assert.Equal(HttpStatusCode.Forbidden, (await w.Member.Delete($"{url}/{byAdmin.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{url}/{foreign.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{url}/{foreign.Id}")).StatusCode); // repetir no duplica

        var entry = Assert.Single((await LogAsync(w)).Items);
        Assert.Equal(ModerationActionType.DeleteMessage, entry.Action);
        Assert.Equal((w.Admin.UserId, w.Member.UserId, foreign.Id, w.GeneralChannelId), (entry.ActorId, entry.TargetUserId, entry.MessageId, entry.ChannelId));
        Assert.DoesNotContain(texto, await (await w.Owner.Get($"{w.Base}/moderation-log")).Content.ReadAsStringAsync());
    }

    // ---------- Silencio de servidor ----------

    [Fact]
    public async Task Silenciar_en_vivo_quita_el_microfono_en_livekit_lo_muestra_en_el_estado_y_sobrevive_a_reconectar()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var room = RoomOf(voice);
        var id = w.Member.UserId.ToString();
        await JoinVoiceAsync(w, voice, Who.Member, "PA_1");
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);

        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Put($"{w.Base}/voice/mutes/{w.Member.UserId}", new { })).StatusCode);

        Assert.Equal(1, Rooms.Count("UpdateParticipant", room, id, "microphone=False;screen=null"));
        Assert.False(Rooms.Rooms[room].Single().MicrophoneAllowed);
        var evt = await owner.WaitForAsync(ChatEvents.VoiceStateChanged, p => Channel(voice.Id)(p)
            && p.GetProperty("participants")[0].GetProperty("serverMuted").GetBoolean());
        Assert.False(evt.GetProperty("participants")[0].GetProperty("selfMute").GetBoolean()); // es independiente del silencio propio
        Assert.True((await ParticipantsAsync(w, voice)).Single().ServerMuted);

        // Reconecta (nueva sesión): el silencio viene de la tabla, no del documento de Redis que se reinicia.
        await PostWebhookAsync(factory, Left(voice.Id, w.Member.UserId, "PA_1"));
        Assert.Empty(await ParticipantsAsync(w, voice));
        var token = await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>();
        Assert.Equal(["screen_share", "screen_share_audio"], SourcesOf(token));
        Rooms.Rooms[room].Clear();
        await JoinVoiceAsync(w, voice, Who.Member, "PA_2");
        Assert.True((await ParticipantsAsync(w, voice)).Single().ServerMuted);
        Assert.Equal(2, Rooms.Count("UpdateParticipant", room, id, "microphone=False;screen=null")); // el de antes + el del webhook

        // Quitar el silencio restaura el permiso en vivo, el estado y los tokens nuevos.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Delete($"{w.Base}/voice/mutes/{w.Member.UserId}")).StatusCode);
        Assert.Equal(1, Rooms.Count("UpdateParticipant", room, id, "microphone=True;screen=null"));
        Assert.True(Rooms.Rooms[room].Single().MicrophoneAllowed);
        Assert.False((await ParticipantsAsync(w, voice)).Single().ServerMuted);
        token = await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>();
        Assert.Equal(["microphone", "screen_share", "screen_share_audio"], SourcesOf(token));

        Assert.Equal([ModerationActionType.VoiceUnmute, ModerationActionType.VoiceMute],
            (await LogAsync(w)).Items.Select(i => i.Action).ToArray());
    }

    [Fact]
    public async Task Un_silencio_puesto_antes_de_conectar_se_aplica_en_el_webhook_de_entrada()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var room = RoomOf(voice);
        var id = w.Member.UserId.ToString();

        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Put($"{w.Base}/voice/mutes/{w.Member.UserId}", new { })).StatusCode);
        Assert.Equal(0, Rooms.Count("UpdateParticipant", room)); // no estaba conectado: nada que aplicar en vivo

        // Entra con un token emitido ANTES del silencio (permiso de micrófono incluido): el webhook se lo quita.
        await JoinVoiceAsync(w, voice, Who.Member);
        Assert.Equal(1, Rooms.Count("UpdateParticipant", room, id, "microphone=False;screen=null"));
        Assert.True((await ParticipantsAsync(w, voice)).Single().ServerMuted);

        // PUT repetido: idempotente (un solo registro) y vuelve a aplicarse en vivo.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Put($"{w.Base}/voice/mutes/{w.Member.UserId}", new { })).StatusCode);
        Assert.Equal(1, await LogCountAsync(w));
        Assert.Equal(2, Rooms.Count("UpdateParticipant", room, id, "microphone=False;screen=null"));
    }

    [Fact]
    public async Task Silenciar_exige_miembro_y_quitar_el_silencio_es_idempotente()
    {
        var w = await World.CreateAsync(factory);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Owner.Put($"{w.Base}/voice/mutes/{w.Outsider.UserId}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Owner.Put($"{w.Base}/voice/mutes/{Guid.NewGuid()}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Delete($"{w.Base}/voice/mutes/{w.Member.UserId}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Delete($"{w.Base}/voice/mutes/{w.Owner.UserId}")).StatusCode);
        Assert.Equal(0, await LogCountAsync(w));
    }

    // ---------- Desconectar y cortar pantalla ----------

    [Fact]
    public async Task Desconectar_saca_de_las_salas_por_la_outbox_sin_expulsar_del_servidor()
    {
        var w = await World.CreateAsync(factory);
        var a = await w.CreateChannelAsync("a");
        var b = await w.CreateChannelAsync("b");
        await JoinVoiceAsync(w, a, Who.Member);
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);
        var id = w.Member.UserId.ToString();

        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/disconnect")).StatusCode);
        Assert.Equal(1, Rooms.Count("RemoveParticipant", RoomOf(a), id));
        Assert.Equal(1, Rooms.Count("RemoveParticipant", RoomOf(b), id));
        Assert.Equal(0, await factory.WithDbAsync(db => db.VoiceCleanups.CountAsync(c => c.ServerId == w.ServerId)));
        Assert.Empty(await ParticipantsAsync(w, a));
        await owner.WaitForAsync(ChatEvents.VoiceStateChanged, Names(a.Id));

        // Sigue siendo miembro y puede volver a entrar.
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Get(w.Base)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, a.Id))).StatusCode);
        Assert.Equal(ModerationActionType.VoiceDisconnect, Assert.Single((await LogAsync(w)).Items).Action);

        // Quien no está en voz: 409 y sin registro.
        Assert.Equal(HttpStatusCode.Conflict, (await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/disconnect")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Admin.Post($"{w.Base}/voice/{w.Outsider.UserId}/disconnect")).StatusCode);
        Assert.Equal(1, await LogCountAsync(w));
    }

    [Fact]
    public async Task Cortar_pantalla_quita_los_permisos_de_pantalla_en_vivo_y_se_registra()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await JoinVoiceAsync(w, voice, Who.Member);

        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/stop-screen")).StatusCode);
        Assert.Equal(1, Rooms.Count("UpdateParticipant", RoomOf(voice), w.Member.UserId.ToString(), "microphone=null;screen=False"));
        Assert.True(Rooms.Rooms[RoomOf(voice)].Single().MicrophoneAllowed); // el micrófono no se toca

        // Hasta que pida otro token: el nuevo vuelve a incluir la pantalla.
        var token = await (await w.Member.Post(TokenUrl(w, voice.Id))).ReadAsync<VoiceToken>();
        Assert.Contains("screen_share", SourcesOf(token));
        Assert.Equal(ModerationActionType.VoiceStopScreen, Assert.Single((await LogAsync(w)).Items).Action);

        // Quien no está en voz: 409.
        var empty = await World.CreateAsync(factory);
        Assert.Equal(HttpStatusCode.Conflict, (await empty.Admin.Post($"{empty.Base}/voice/{empty.Member.UserId}/stop-screen")).StatusCode);
        Assert.Equal(0, await LogCountAsync(empty));
    }

    // ---------- Registro ----------

    [Fact]
    public async Task El_registro_anota_cada_accion_pagina_por_cursor_y_se_borra_con_el_servidor()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        var member = w.Member.UserId;
        await JoinVoiceAsync(w, voice, Who.Member);
        var url = $"{w.Base}/channels/{w.GeneralChannelId}/messages";
        var message = await (await w.Member.Post(url, new { content = "hola" })).ReadAsync<MessageDto>();

        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{url}/{message.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Put($"{w.Base}/voice/mutes/{member}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{w.Base}/voice/mutes/{member}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Post($"{w.Base}/voice/{member}/stop-screen")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Post($"{w.Base}/voice/{member}/disconnect")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Put($"{w.Base}/bans/{member}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{w.Base}/bans/{member}")).StatusCode);
        var invite = await w.CreateInviteAsync();
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{w.Base}/members/{member}")).StatusCode);

        var all = await LogAsync(w);
        Assert.False(all.HasMore);
        Assert.Equal(
            [ModerationActionType.Kick, ModerationActionType.Unban, ModerationActionType.Ban, ModerationActionType.VoiceDisconnect,
             ModerationActionType.VoiceStopScreen, ModerationActionType.VoiceUnmute, ModerationActionType.VoiceMute, ModerationActionType.DeleteMessage],
            all.Items.Select(i => i.Action).ToArray()); // de la más nueva a la más antigua
        Assert.All(all.Items, i => Assert.Equal(("Admin", "Miembro"), (i.ActorName, i.TargetName)));

        // Paginación por cursor (Id de la última entrada de la página).
        var first = await LogAsync(w, "?limit=3");
        Assert.Equal(3, first.Items.Count);
        Assert.True(first.HasMore);
        var second = await LogAsync(w, $"?limit=3&before={first.Items[^1].Id}");
        var third = await LogAsync(w, $"?limit=3&before={second.Items[^1].Id}");
        Assert.Equal(all.Items.Select(i => i.Id), first.Items.Concat(second.Items).Concat(third.Items).Select(i => i.Id));
        Assert.Equal(2, third.Items.Count);
        Assert.False(third.HasMore);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Get($"{w.Base}/moderation-log?limit=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Get($"{w.Base}/moderation-log?limit=101")).StatusCode);

        // Aislado por servidor y en cascada con él.
        var other = await World.CreateAsync(factory);
        Assert.Empty((await LogAsync(other)).Items);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Delete(w.Base)).StatusCode);
        Assert.Equal(0, await LogCountAsync(w));
        Assert.False(await factory.WithDbAsync(db => db.ServerBans.AnyAsync(b => b.ServerId == w.ServerId)));
        Assert.False(await factory.WithDbAsync(db => db.VoiceMutes.AnyAsync(m => m.ServerId == w.ServerId)));
    }
}

/// <summary>Con LiveKit caído: lo persistido manda y se reaplica solo.</summary>
public class ModerationLiveKitFailureTests
{
    [Fact]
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
        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Put($"{w.Base}/voice/mutes/{w.Member.UserId}", new { })).StatusCode);
        Assert.True(rooms.Count("UpdateParticipant", room) >= 1);
        Assert.True(rooms.Rooms[room].Single().MicrophoneAllowed); // LiveKit no lo aplicó...
        Assert.True(await f.WithDbAsync(db => db.VoiceMutes.AnyAsync(m => m.UserId == w.Member.UserId))); // ...pero el silencio está guardado
        var shown = (await (await w.Owner.Get($"{w.Base}/voice")).ReadAsync<List<VoiceChannelState>>()).Single(s => s.ChannelId == voice.Id);
        Assert.True(shown.Participants.Single().ServerMuted);

        rooms.Fail = false;
        await f.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        Assert.False(rooms.Rooms[room].Single().MicrophoneAllowed);
    }

    [Fact]
    public async Task Con_livekit_caido_desconectar_queda_pendiente_y_se_aplica_aunque_siga_siendo_miembro()
    {
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        var rooms = f.FakeRooms!;
        var w = await World.CreateAsync(f);
        var voice = await w.CreateChannelAsync();
        var room = $"voice-{voice.Id:N}";
        rooms.Add(room, w.Member.UserId);
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Post(TokenUrl(w, voice.Id))).StatusCode); // su último token es de este canal
        await PostWebhookAsync(f, Joined(voice.Id, w.Member.UserId));

        rooms.Fail = true;
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/disconnect")).StatusCode);
        Assert.Equal(1, await f.WithDbAsync(db => db.VoiceCleanups.CountAsync()));

        rooms.Fail = false;
        await f.Services.GetRequiredService<VoiceReconciliationService>().RunOnceAsync(default);
        Assert.Equal(0, await f.WithDbAsync(db => db.VoiceCleanups.CountAsync()));
        Assert.Empty(rooms.Rooms[room]);
    }

    [Fact]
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
        Assert.Equal(HttpStatusCode.BadGateway, (await w.Admin.Post($"{w.Base}/voice/{w.Member.UserId}/stop-screen")).StatusCode);
        Assert.Equal(0, await f.WithDbAsync(db => db.ModerationActions.CountAsync()));
    }
}
