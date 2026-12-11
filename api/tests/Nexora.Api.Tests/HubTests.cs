using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using StackExchange.Redis;

namespace Nexora.Api.Tests;

[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(HubTests))]
[ParallelGroup(Tandas.T2)]
public class HubTests(ApiFactory factory)
{
    private static string Messages(World w) => $"{w.Base}/channels/{w.GeneralChannelId}/messages";

    private static Func<JsonElement, bool> Text(string content) =>
        p => p.GetProperty("message").GetProperty("content").GetString() == content;

    private static Func<JsonElement, bool> User(Guid id) =>
        p => p.GetProperty("userId").GetGuid() == id;

    [Test]
    public async Task Rechaza_la_conexion_sin_token_o_con_token_invalido()
    {
        var anonymous = await HubProbe.TryConnectAsync(factory, null);
        await Assert.That(anonymous).IsOfType(typeof(HttpRequestException));
        await Assert.That(((HttpRequestException)anonymous!).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

        var forged = await HubProbe.TryConnectAsync(factory, "esto.no.es-un-jwt");
        await Assert.That((forged as HttpRequestException)?.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Recibe_MessageCreated_Updated_y_Deleted_del_servidor()
    {
        var w = await World.CreateAsync(factory);
        await using var member = await HubProbe.ConnectAsync(factory, w.Member);

        var created = await w.Owner.Post(Messages(w), new { content = "hola desde REST" });
        var message = await created.ReadAsync<Nexora.Api.Messages.MessageDto>();

        var evt = await member.WaitForAsync(ChatEvents.MessageCreated, Text("hola desde REST"));
        await Assert.That(evt.GetProperty("serverId").GetGuid()).IsEqualTo(w.ServerId);
        await Assert.That(evt.GetProperty("message").GetProperty("id").GetGuid()).IsEqualTo(message.Id);
        await Assert.That(evt.GetProperty("message").GetProperty("author").GetProperty("id").GetGuid()).IsEqualTo(w.Owner.UserId);

        await w.Owner.Patch($"{Messages(w)}/{message.Id}", new { content = "editado" });
        await member.WaitForAsync(ChatEvents.MessageUpdated, Text("editado"));

        await w.Owner.Delete($"{Messages(w)}/{message.Id}");
        var deleted = await member.WaitForAsync(ChatEvents.MessageDeleted);
        await Assert.That(deleted.GetProperty("messageId").GetGuid()).IsEqualTo(message.Id);
        await Assert.That(deleted.GetProperty("channelId").GetGuid()).IsEqualTo(w.GeneralChannelId);
    }

    [Test]
    public async Task No_recibe_eventos_de_servidores_ajenos()
    {
        var a = await World.CreateAsync(factory);
        var b = await World.CreateAsync(factory);
        await using var inA = await HubProbe.ConnectAsync(factory, a.Member);
        await using var inB = await HubProbe.ConnectAsync(factory, b.Member);
        await using var nobody = await HubProbe.ConnectAsync(factory, a.Outsider);

        await a.Owner.Post(Messages(a), new { content = "solo para A" });
        await a.Owner.Post($"{a.Base}/channels", new { name = "nuevo", type = "Text" });

        await inA.WaitForAsync(ChatEvents.MessageCreated, Text("solo para A"));
        await inA.WaitForAsync(ChatEvents.ChannelCreated);
        await inB.AssertNoneAsync(ChatEvents.MessageCreated);
        await inB.AssertNoneAsync(ChatEvents.ChannelCreated, waitMs: 0);
        await nobody.AssertNoneAsync(ChatEvents.MessageCreated, waitMs: 0);
    }

    [Test]
    public async Task Al_ser_expulsado_deja_de_recibir_eventos_de_inmediato()
    {
        var w = await World.CreateAsync(factory);
        await using var member = await HubProbe.ConnectAsync(factory, w.Member);
        await using var second = await HubProbe.ConnectAsync(factory, w.Member); // otra pestaña
        await using var admin = await HubProbe.ConnectAsync(factory, w.Admin);

        await w.Owner.Post(Messages(w), new { content = "antes" });
        await member.WaitForAsync(ChatEvents.MessageCreated, Text("antes"));

        await Assert.That((await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        // El expulsado se entera de su salida; el resto, también.
        await member.WaitForAsync(ChatEvents.MemberLeft, p => p.GetProperty("userId").GetGuid() == w.Member.UserId);
        await admin.WaitForAsync(ChatEvents.MemberLeft, p => p.GetProperty("userId").GetGuid() == w.Member.UserId);

        await w.Owner.Post(Messages(w), new { content = "despues" });
        await admin.WaitForAsync(ChatEvents.MessageCreated, Text("despues"));
        await member.AssertNoneAsync(ChatEvents.MessageCreated, Text("despues"));
        await second.AssertNoneAsync(ChatEvents.MessageCreated, Text("despues"), waitMs: 0);
    }

    [Test]
    public async Task Al_abandonar_o_borrarse_el_servidor_las_conexiones_salen_del_grupo()
    {
        var w = await World.CreateAsync(factory);
        await using var leaver = await HubProbe.ConnectAsync(factory, w.Member);
        await using var admin = await HubProbe.ConnectAsync(factory, w.Admin);

        await Assert.That((await w.Member.Delete($"{w.Base}/members/me")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await admin.WaitForAsync(ChatEvents.MemberLeft, User2(w.Member.UserId));
        await leaver.AssertNoneAsync(ChatEvents.MemberLeft);

        await w.Owner.Post(Messages(w), new { content = "tras irse" });
        await admin.WaitForAsync(ChatEvents.MessageCreated, Text("tras irse"));
        await leaver.AssertNoneAsync(ChatEvents.MessageCreated, waitMs: 0);

        await Assert.That((await w.Owner.Delete(w.Base)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        var deleted = await admin.WaitForAsync(ChatEvents.ServerDeleted);
        await Assert.That(deleted.GetProperty("serverId").GetGuid()).IsEqualTo(w.ServerId);
    }

    private static Func<JsonElement, bool> User2(Guid id) => p => p.GetProperty("userId").GetGuid() == id;

    [Test]
    public async Task Quien_se_une_con_la_sesion_abierta_recibe_los_eventos_sin_reconectar()
    {
        var w = await World.CreateAsync(factory);
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);
        await using var newcomer = await HubProbe.ConnectAsync(factory, w.Outsider);
        var invite = await w.CreateInviteAsync();

        await Assert.That((await w.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        var joined = await owner.WaitForAsync(ChatEvents.MemberJoined);
        await Assert.That(joined.GetProperty("member").GetProperty("userId").GetGuid()).IsEqualTo(w.Outsider.UserId);
        await Assert.That(joined.GetProperty("member").GetProperty("role").GetString()).IsEqualTo("Member");

        await w.Owner.Post(Messages(w), new { content = "bienvenida" });
        await newcomer.WaitForAsync(ChatEvents.MessageCreated, Text("bienvenida"));
    }

    [Test]
    public async Task Eventos_de_canales_y_miembros()
    {
        var w = await World.CreateAsync(factory);
        await using var member = await HubProbe.ConnectAsync(factory, w.Member);

        var channel = await w.CreateChannelAsync("charla", "Text");
        var created = await member.WaitForAsync(ChatEvents.ChannelCreated);
        await Assert.That(created.GetProperty("channel").GetProperty("id").GetGuid()).IsEqualTo(channel.Id);
        await Assert.That(created.GetProperty("channel").GetProperty("type").GetString()).IsEqualTo("Text");

        await w.Owner.Patch($"{w.Base}/channels/{channel.Id}", new { name = "charla2" });
        var updated = await member.WaitForAsync(ChatEvents.ChannelUpdated);
        await Assert.That(updated.GetProperty("channel").GetProperty("name").GetString()).IsEqualTo("charla2");

        await w.Owner.Delete($"{w.Base}/channels/{channel.Id}");
        var deleted = await member.WaitForAsync(ChatEvents.ChannelDeleted);
        await Assert.That(deleted.GetProperty("channelId").GetGuid()).IsEqualTo(channel.Id);

        await w.Owner.Patch($"{w.Base}/members/{w.Admin.UserId}", new { role = "Member" });
        var role = await member.WaitForAsync(ChatEvents.MemberRoleChanged);
        await Assert.That(role.GetProperty("userId").GetGuid()).IsEqualTo(w.Admin.UserId);
        await Assert.That(role.GetProperty("role").GetString()).IsEqualTo("Member");
    }

    [Test]
    public async Task Typing_llega_al_resto_pero_no_a_quien_lo_envia_y_se_limita_a_uno_cada_3_s()
    {
        var w = await World.CreateAsync(factory);
        await using var typist = await HubProbe.ConnectAsync(factory, w.Member);
        await using var other = await HubProbe.ConnectAsync(factory, w.Owner);

        await typist.Connection.InvokeAsync("Typing", w.ServerId, w.GeneralChannelId);
        await typist.Connection.InvokeAsync("Typing", w.ServerId, w.GeneralChannelId); // dentro de los 3 s: se descarta

        var typing = await other.WaitForAsync(ChatEvents.Typing);
        await Assert.That(typing.GetProperty("serverId").GetGuid()).IsEqualTo(w.ServerId);
        await Assert.That(typing.GetProperty("channelId").GetGuid()).IsEqualTo(w.GeneralChannelId);
        await Assert.That(typing.GetProperty("user").GetProperty("id").GetGuid()).IsEqualTo(w.Member.UserId);
        await Assert.That(typing.GetProperty("user").GetProperty("displayName").GetString()).IsEqualTo("Miembro");
        await Task.Delay(500);
        await Assert.That(other.Count(ChatEvents.Typing)).IsEqualTo(1);
        await Assert.That(typist.Count(ChatEvents.Typing)).IsEqualTo(0);

        // Otro canal, otra cuenta atrás.
        var second = await w.CreateChannelAsync("otro", "Text");
        await typist.Connection.InvokeAsync("Typing", w.ServerId, second.Id);
        await other.WaitForAsync(ChatEvents.Typing, p => p.GetProperty("channelId").GetGuid() == second.Id);
    }

    [Test]
    public async Task Typing_valida_membresia_y_tipo_de_canal()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await using var outsider = await HubProbe.ConnectAsync(factory, w.Outsider);
        await using var member = await HubProbe.ConnectAsync(factory, w.Member);
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);

        await Assert.That(() => outsider.Connection.InvokeAsync("Typing", w.ServerId, w.GeneralChannelId)).ThrowsExactly<HubException>();
        await Assert.That(() => member.Connection.InvokeAsync("Typing", w.ServerId, voice.Id)).ThrowsExactly<HubException>();
        var other = await World.CreateAsync(factory);
        await Assert.That(() => member.Connection.InvokeAsync("Typing", w.ServerId, other.GeneralChannelId)).ThrowsExactly<HubException>();
        await owner.AssertNoneAsync(ChatEvents.Typing);
    }

    [Test]
    public async Task Presencia_online_y_offline_con_varias_conexiones()
    {
        var w = await World.CreateAsync(factory);
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);

        async Task<bool> OnlineInList(Guid userId)
        {
            var members = await (await w.Owner.Get($"{w.Base}/members")).ReadAsync<List<Nexora.Api.Servers.MemberResponse>>();
            return members.Single(m => m.UserId == userId).Online;
        }

        await Assert.That(await OnlineInList(w.Member.UserId)).IsFalse();
        await Assert.That(await OnlineInList(w.Owner.UserId)).IsTrue();

        var first = await HubProbe.ConnectAsync(factory, w.Member);
        var online = await owner.WaitForAsync(ChatEvents.PresenceChanged, p => User(w.Member.UserId)(p) && p.GetProperty("online").GetBoolean());
        await Assert.That(online.GetProperty("online").GetBoolean()).IsTrue();
        await Assert.That(await OnlineInList(w.Member.UserId)).IsTrue();

        var second = await HubProbe.ConnectAsync(factory, w.Member);
        await first.DisposeAsync();
        await Task.Delay(500);
        await Assert.That(await OnlineInList(w.Member.UserId)).IsTrue(); // sigue la otra conexión
        await Assert.That(owner.Count(ChatEvents.PresenceChanged, p => User(w.Member.UserId)(p) && !p.GetProperty("online").GetBoolean())).IsEqualTo(0);

        await second.DisposeAsync();
        await owner.WaitForAsync(ChatEvents.PresenceChanged, p => User(w.Member.UserId)(p) && !p.GetProperty("online").GetBoolean());
        await Assert.That(await OnlineInList(w.Member.UserId)).IsFalse();
    }

    [Test]
    public async Task El_token_de_la_query_y_el_contenido_no_aparecen_en_los_logs()
    {
        await using var traced = new ApiFactory();
        await traced.InitializeAsync();
        traced.Settings["Logging:LogLevel:Default"] = "Trace";
        traced.Settings["Logging:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics"] = "Trace";
        var w = await World.CreateAsync(traced);
        var secretText = "contenido-secreto-" + Guid.NewGuid().ToString("N");

        await using (var probe = await HubProbe.ConnectAsync(traced, w.Member))
        {
            await w.Owner.Post($"{w.Base}/channels/{w.GeneralChannelId}/messages", new { content = secretText });
            await probe.WaitForAsync(ChatEvents.MessageCreated);
        }
        await Task.Delay(200);

        var logs = traced.Logs.ToArray();
        await Assert.That(logs).IsNotEmpty();
        // Si falla, el mensaje indica la categoría de la línea (nunca su contenido, que podría ser el secreto).
        var leaks = logs.Where(l => l.Contains(w.Member.AccessToken) || l.Contains("access_token")
            || l.Contains(w.Owner.AccessToken) || l.Contains(secretText)).Select(l => l.Split(':')[0]).ToList();
        await Assert.That(leaks.Count == 0).IsTrue().Because("Categorías que filtran datos: " + string.Join(", ", leaks));
    }
}

[NotInParallel(nameof(LogPrivacyTests))]
public class LogPrivacyTests
{
    [Test]
    public async Task Una_regla_de_log_especifica_de_proveedor_no_reactiva_el_log_de_peticiones()
    {
        await using var traced = new ApiFactory();
        await traced.InitializeAsync();
        // Las reglas de un proveedor concreto ganan a las generales: así se podría reactivar el log con la query.
        traced.Settings["Logging:Capture:LogLevel:Default"] = "Trace";
        traced.Settings["Logging:Capture:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics"] = "Trace";
        var w = await World.CreateAsync(traced);

        await using (var probe = await HubProbe.ConnectAsync(traced, w.Member)) { }
        await Task.Delay(200);

        var logs = traced.Logs.ToArray();
        await Assert.That(logs).IsNotEmpty();
        await Assert.That(logs).DoesNotContain(l => l.Contains(w.Member.AccessToken) || l.Contains("access_token"));
    }
}

[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(PresenceReaperTests))]
[ParallelGroup(Tandas.T3)]
public class PresenceReaperTests(ApiFactory factory)
{
    [Test]
    public async Task Una_instancia_caida_no_deja_usuarios_online_para_siempre()
    {
        var w = await World.CreateAsync(factory);
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);

        // «Otra instancia» registra una conexión y muere hace 10 minutos: nadie la renueva ni la cierra.
        var past = new FixedTime(DateTimeOffset.UtcNow.AddMinutes(-10));
        var ghost = new RealtimeState(
            factory.Services.GetRequiredService<IConnectionMultiplexer>(),
            factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Nexora.Api.Common.RedisOptions>>(),
            factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Nexora.Api.Common.PresenceOptions>>(), past);
        await Assert.That(await ghost.RegisterAsync("conexion-fantasma", w.Member.UserId)).IsTrue();

        var live = factory.Services.GetRequiredService<RealtimeState>();
        await Assert.That(await live.GetConnectionsAsync(w.Member.UserId)).IsEmpty(); // ya caducada: no cuenta como conectada

        var heartbeat = factory.Services.GetRequiredService<PresenceHeartbeatService>();
        await heartbeat.RunOnceAsync();

        await owner.WaitForAsync(ChatEvents.PresenceChanged,
            p => p.GetProperty("userId").GetGuid() == w.Member.UserId && !p.GetProperty("online").GetBoolean());
    }
}
