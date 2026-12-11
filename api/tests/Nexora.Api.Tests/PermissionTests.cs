using System.Net;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Channels;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(PermissionTests))]
[ParallelGroup(Tandas.T1)]
public class PermissionTests(ApiFactory factory)
{
    private static async Task AssertStatus(HttpResponseMessage response, HttpStatusCode expected) =>
        await Assert.That(response.StatusCode).IsEqualTo(expected);

    [Test]
    [Arguments(Who.Owner, HttpStatusCode.OK)]
    [Arguments(Who.Admin, HttpStatusCode.OK)]
    [Arguments(Who.Member, HttpStatusCode.OK)]
    [Arguments(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Ver_servidor_canales_y_miembros(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        var user = world.As(who);
        await AssertStatus(await user.Get(world.Base), expected);
        await AssertStatus(await user.Get($"{world.Base}/channels"), expected);
        await AssertStatus(await user.Get($"{world.Base}/members"), expected);
    }

    [Test]
    [Arguments(Who.Owner, HttpStatusCode.OK)]
    [Arguments(Who.Admin, HttpStatusCode.OK)]
    [Arguments(Who.Member, HttpStatusCode.Forbidden)]
    [Arguments(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Renombrar_servidor_requiere_admin(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        var response = await world.As(who).Patch(world.Base, new { name = "Nuevo nombre" });
        await AssertStatus(response, expected);
        if (expected == HttpStatusCode.OK) await Assert.That((await response.ReadAsync<ServerResponse>()).Name).IsEqualTo("Nuevo nombre");
    }

    [Test]
    [Arguments(Who.Owner, HttpStatusCode.NoContent)]
    [Arguments(Who.Admin, HttpStatusCode.Forbidden)]
    [Arguments(Who.Member, HttpStatusCode.Forbidden)]
    [Arguments(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Borrar_servidor_requiere_owner(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        await AssertStatus(await world.As(who).Delete(world.Base), expected);
        if (expected == HttpStatusCode.NoContent)
        {
            await AssertStatus(await world.Owner.Get(world.Base), HttpStatusCode.NotFound);
            await Assert.That(await factory.WithDbAsync(db => db.Channels.AnyAsync(c => c.ServerId == world.ServerId))).IsFalse();
        }
    }

    [Test]
    [Arguments(Who.Owner, HttpStatusCode.Created)]
    [Arguments(Who.Admin, HttpStatusCode.Created)]
    [Arguments(Who.Member, HttpStatusCode.Forbidden)]
    [Arguments(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Crear_canal_requiere_admin(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        await AssertStatus(await world.As(who).Post($"{world.Base}/channels", new { name = "nuevo", type = "Text" }), expected);
    }

    [Test]
    [Arguments(Who.Owner, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [Arguments(Who.Admin, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [Arguments(Who.Member, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [Arguments(Who.Outsider, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    public async Task Editar_y_borrar_canal_requieren_admin(Who who, HttpStatusCode edit, HttpStatusCode delete)
    {
        var world = await World.CreateAsync(factory);
        var channel = await world.CreateChannelAsync();
        var user = world.As(who);
        await AssertStatus(await user.Patch($"{world.Base}/channels/{channel.Id}", new { name = "renombrado", position = 3 }), edit);
        await AssertStatus(await user.Delete($"{world.Base}/channels/{channel.Id}"), delete);
    }

    [Test]
    public async Task Crear_canal_valida_tipo_nombre_y_posicion()
    {
        var world = await World.CreateAsync(factory);
        var url = $"{world.Base}/channels";
        await AssertStatus(await world.Owner.Post(url, new { name = "x", type = "Bogus" }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Post(url, new { name = "x", type = 1 }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Post(url, new { name = "x", type = "99" }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Post(url, new { name = "x" }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Post(url, new { name = "", type = "Text" }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Post(url, new { name = new string('c', 101), type = "Text" }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Post(url, new { name = "x", type = "Text", position = -1 }), HttpStatusCode.BadRequest);

        var voice = await world.Owner.Post(url, new { name = "sala", type = "Voice" });
        await AssertStatus(voice, HttpStatusCode.Created);
        var body = await voice.ReadAsync<ChannelResponse>();
        await Assert.That(body.Type).IsEqualTo(ChannelType.Voice);
        await Assert.That(body.Position).IsEqualTo(1);
        await Assert.That(await (await world.Owner.Get(url)).Content.ReadAsStringAsync()).Contains("\"Voice\"");
    }

    [Test]
    public async Task Crear_servidor_deja_owner_y_canal_general()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/servers", new { name = "  Mi servidor  " });
        await AssertStatus(response, HttpStatusCode.Created);
        var server = await response.ReadAsync<ServerResponse>();
        await Assert.That(server.Name).IsEqualTo("Mi servidor");
        await Assert.That(server.Role).IsEqualTo(ServerRole.Owner);

        var channels = await (await user.Get($"/api/servers/{server.Id}/channels")).ReadAsync<List<ChannelResponse>>();
        var general = await Assert.That(channels).HasSingleItem();
        await Assert.That(general.Name).IsEqualTo("general");
        await Assert.That(general.Type).IsEqualTo(ChannelType.Text);

        await AssertStatus(await user.Post("/api/servers", new { name = "" }), HttpStatusCode.BadRequest);
        await AssertStatus(await user.Post("/api/servers", new { name = new string('s', 101) }), HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Listar_servidores_devuelve_solo_los_propios()
    {
        var world = await World.CreateAsync(factory);
        await Assert.That(await (await world.Member.Get("/api/servers")).ReadAsync<List<ServerResponse>>()).Contains(s => s.Id == world.ServerId);
        await Assert.That(await (await world.Outsider.Get("/api/servers")).ReadAsync<List<ServerResponse>>()).IsEmpty();
    }

    [Test]
    [Arguments(Who.Owner, HttpStatusCode.NoContent)]
    [Arguments(Who.Admin, HttpStatusCode.Forbidden)]
    [Arguments(Who.Member, HttpStatusCode.Forbidden)]
    [Arguments(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Cambiar_rol_solo_lo_hace_el_owner(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        await AssertStatus(await world.As(who).Patch($"{world.Base}/members/{world.Member.UserId}", new { role = "Admin" }), expected);
    }

    [Test]
    public async Task Cambiar_rol_rechaza_owner_valores_invalidos_y_el_rol_del_owner()
    {
        var world = await World.CreateAsync(factory);
        var member = $"{world.Base}/members/{world.Member.UserId}";
        await AssertStatus(await world.Owner.Patch(member, new { role = "Owner" }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Patch(member, new { role = "Superman" }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Patch(member, new { role = 1 }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Patch(member, new { }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Patch($"{world.Base}/members/{world.Owner.UserId}", new { role = "Member" }), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Owner.Patch($"{world.Base}/members/{Guid.NewGuid()}", new { role = "Member" }), HttpStatusCode.NotFound);

        await AssertStatus(await world.Owner.Patch(member, new { role = "Admin" }), HttpStatusCode.NoContent);
        var members = await (await world.Owner.Get($"{world.Base}/members")).ReadAsync<List<MemberResponse>>();
        await Assert.That(members.Single(m => m.UserId == world.Member.UserId).Role).IsEqualTo(ServerRole.Admin);
        await Assert.That(members[0].Role).IsEqualTo(ServerRole.Owner);
    }

    [Test]
    public async Task Expulsar_respeta_la_jerarquia()
    {
        var world = await World.CreateAsync(factory);
        var extra = await factory.CreateUserAsync();
        await factory.AddMemberAsync(world.ServerId, extra, ServerRole.Member);

        await AssertStatus(await world.Member.Delete($"{world.Base}/members/{extra.UserId}"), HttpStatusCode.Forbidden);
        await AssertStatus(await world.Outsider.Delete($"{world.Base}/members/{extra.UserId}"), HttpStatusCode.NotFound);
        await AssertStatus(await world.Admin.Delete($"{world.Base}/members/{world.Owner.UserId}"), HttpStatusCode.Forbidden);
        await AssertStatus(await world.Owner.Delete($"{world.Base}/members/{world.Owner.UserId}"), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Admin.Delete($"{world.Base}/members/{world.Admin.UserId}"), HttpStatusCode.BadRequest);
        await AssertStatus(await world.Admin.Delete($"{world.Base}/members/{Guid.NewGuid()}"), HttpStatusCode.NotFound);

        await AssertStatus(await world.Admin.Delete($"{world.Base}/members/{extra.UserId}"), HttpStatusCode.NoContent);
        await AssertStatus(await extra.Get(world.Base), HttpStatusCode.NotFound);

        var otherAdmin = await factory.CreateUserAsync();
        await factory.AddMemberAsync(world.ServerId, otherAdmin, ServerRole.Admin);
        await AssertStatus(await world.Admin.Delete($"{world.Base}/members/{otherAdmin.UserId}"), HttpStatusCode.Forbidden);
        await AssertStatus(await world.Owner.Delete($"{world.Base}/members/{otherAdmin.UserId}"), HttpStatusCode.NoContent);
    }

    [Test]
    [Arguments(Who.Owner, HttpStatusCode.Forbidden)]
    [Arguments(Who.Admin, HttpStatusCode.NoContent)]
    [Arguments(Who.Member, HttpStatusCode.NoContent)]
    [Arguments(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Abandonar_servidor_excepto_el_owner(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        var user = world.As(who);
        await AssertStatus(await user.Delete($"{world.Base}/members/me"), expected);
        if (expected == HttpStatusCode.NoContent) await AssertStatus(await user.Get(world.Base), HttpStatusCode.NotFound);
    }

    [Test]
    [Arguments(Who.Owner, HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [Arguments(Who.Admin, HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [Arguments(Who.Member, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [Arguments(Who.Outsider, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    public async Task Crear_listar_y_revocar_invitaciones_requiere_admin(
        Who who, HttpStatusCode create, HttpStatusCode list, HttpStatusCode revoke)
    {
        var world = await World.CreateAsync(factory);
        var existing = await world.CreateInviteAsync();
        var user = world.As(who);

        await AssertStatus(await user.Post($"{world.Base}/invites", new { }), create);
        await AssertStatus(await user.Get($"{world.Base}/invites"), list);
        await AssertStatus(await user.Delete($"{world.Base}/invites/{existing.Id}"), revoke);
    }

    [Test]
    public async Task Aceptar_invitacion_es_posible_para_cualquier_usuario_autenticado_y_no_para_anonimos()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync();

        await AssertStatus(await factory.CreateAnonymous().PostAsync($"/api/invites/{invite.Code}/accept", null), HttpStatusCode.Unauthorized);

        var accepted = await world.Outsider.Post($"/api/invites/{invite.Code}/accept");
        await AssertStatus(accepted, HttpStatusCode.OK);
        await Assert.That((await accepted.ReadAsync<ServerResponse>()).Role).IsEqualTo(ServerRole.Member);
        await AssertStatus(await world.Outsider.Get(world.Base), HttpStatusCode.OK);

        await AssertStatus(await world.Outsider.Post("/api/invites/no-existe/accept"), HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Los_miembros_no_exponen_correos()
    {
        var world = await World.CreateAsync(factory);
        var json = await (await world.Member.Get($"{world.Base}/members")).Content.ReadAsStringAsync();
        await Assert.That(json).DoesNotContain(world.Owner.Email);
        await Assert.That(json).DoesNotContain(world.Member.Email);
        await Assert.That(json.ToLowerInvariant()).DoesNotContain("email");
        await Assert.That(json).Contains("displayName");
    }
}
