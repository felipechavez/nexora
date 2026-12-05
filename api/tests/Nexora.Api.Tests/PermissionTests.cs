using System.Net;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Channels;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

public class PermissionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static void AssertStatus(HttpResponseMessage response, HttpStatusCode expected) =>
        Assert.Equal(expected, response.StatusCode);

    [Theory]
    [InlineData(Who.Owner, HttpStatusCode.OK)]
    [InlineData(Who.Admin, HttpStatusCode.OK)]
    [InlineData(Who.Member, HttpStatusCode.OK)]
    [InlineData(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Ver_servidor_canales_y_miembros(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        var user = world.As(who);
        AssertStatus(await user.Get(world.Base), expected);
        AssertStatus(await user.Get($"{world.Base}/channels"), expected);
        AssertStatus(await user.Get($"{world.Base}/members"), expected);
    }

    [Theory]
    [InlineData(Who.Owner, HttpStatusCode.OK)]
    [InlineData(Who.Admin, HttpStatusCode.OK)]
    [InlineData(Who.Member, HttpStatusCode.Forbidden)]
    [InlineData(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Renombrar_servidor_requiere_admin(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        var response = await world.As(who).Patch(world.Base, new { name = "Nuevo nombre" });
        AssertStatus(response, expected);
        if (expected == HttpStatusCode.OK) Assert.Equal("Nuevo nombre", (await response.ReadAsync<ServerResponse>()).Name);
    }

    [Theory]
    [InlineData(Who.Owner, HttpStatusCode.NoContent)]
    [InlineData(Who.Admin, HttpStatusCode.Forbidden)]
    [InlineData(Who.Member, HttpStatusCode.Forbidden)]
    [InlineData(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Borrar_servidor_requiere_owner(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        AssertStatus(await world.As(who).Delete(world.Base), expected);
        if (expected == HttpStatusCode.NoContent)
        {
            AssertStatus(await world.Owner.Get(world.Base), HttpStatusCode.NotFound);
            Assert.False(await factory.WithDbAsync(db => db.Channels.AnyAsync(c => c.ServerId == world.ServerId)));
        }
    }

    [Theory]
    [InlineData(Who.Owner, HttpStatusCode.Created)]
    [InlineData(Who.Admin, HttpStatusCode.Created)]
    [InlineData(Who.Member, HttpStatusCode.Forbidden)]
    [InlineData(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Crear_canal_requiere_admin(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        AssertStatus(await world.As(who).Post($"{world.Base}/channels", new { name = "nuevo", type = "Text" }), expected);
    }

    [Theory]
    [InlineData(Who.Owner, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [InlineData(Who.Admin, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [InlineData(Who.Member, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData(Who.Outsider, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    public async Task Editar_y_borrar_canal_requieren_admin(Who who, HttpStatusCode edit, HttpStatusCode delete)
    {
        var world = await World.CreateAsync(factory);
        var channel = await world.CreateChannelAsync();
        var user = world.As(who);
        AssertStatus(await user.Patch($"{world.Base}/channels/{channel.Id}", new { name = "renombrado", position = 3 }), edit);
        AssertStatus(await user.Delete($"{world.Base}/channels/{channel.Id}"), delete);
    }

    [Fact]
    public async Task Crear_canal_valida_tipo_nombre_y_posicion()
    {
        var world = await World.CreateAsync(factory);
        var url = $"{world.Base}/channels";
        AssertStatus(await world.Owner.Post(url, new { name = "x", type = "Bogus" }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Post(url, new { name = "x", type = 1 }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Post(url, new { name = "x", type = "99" }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Post(url, new { name = "x" }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Post(url, new { name = "", type = "Text" }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Post(url, new { name = new string('c', 101), type = "Text" }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Post(url, new { name = "x", type = "Text", position = -1 }), HttpStatusCode.BadRequest);

        var voice = await world.Owner.Post(url, new { name = "sala", type = "Voice" });
        AssertStatus(voice, HttpStatusCode.Created);
        var body = await voice.ReadAsync<ChannelResponse>();
        Assert.Equal(ChannelType.Voice, body.Type);
        Assert.Equal(1, body.Position);
        Assert.Contains("\"Voice\"", await (await world.Owner.Get(url)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Crear_servidor_deja_owner_y_canal_general()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/servers", new { name = "  Mi servidor  " });
        AssertStatus(response, HttpStatusCode.Created);
        var server = await response.ReadAsync<ServerResponse>();
        Assert.Equal("Mi servidor", server.Name);
        Assert.Equal(ServerRole.Owner, server.Role);

        var channels = await (await user.Get($"/api/servers/{server.Id}/channels")).ReadAsync<List<ChannelResponse>>();
        var general = Assert.Single(channels);
        Assert.Equal("general", general.Name);
        Assert.Equal(ChannelType.Text, general.Type);

        AssertStatus(await user.Post("/api/servers", new { name = "" }), HttpStatusCode.BadRequest);
        AssertStatus(await user.Post("/api/servers", new { name = new string('s', 101) }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Listar_servidores_devuelve_solo_los_propios()
    {
        var world = await World.CreateAsync(factory);
        Assert.Contains(await (await world.Member.Get("/api/servers")).ReadAsync<List<ServerResponse>>(), s => s.Id == world.ServerId);
        Assert.Empty(await (await world.Outsider.Get("/api/servers")).ReadAsync<List<ServerResponse>>());
    }

    [Theory]
    [InlineData(Who.Owner, HttpStatusCode.NoContent)]
    [InlineData(Who.Admin, HttpStatusCode.Forbidden)]
    [InlineData(Who.Member, HttpStatusCode.Forbidden)]
    [InlineData(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Cambiar_rol_solo_lo_hace_el_owner(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        AssertStatus(await world.As(who).Patch($"{world.Base}/members/{world.Member.UserId}", new { role = "Admin" }), expected);
    }

    [Fact]
    public async Task Cambiar_rol_rechaza_owner_valores_invalidos_y_el_rol_del_owner()
    {
        var world = await World.CreateAsync(factory);
        var member = $"{world.Base}/members/{world.Member.UserId}";
        AssertStatus(await world.Owner.Patch(member, new { role = "Owner" }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Patch(member, new { role = "Superman" }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Patch(member, new { role = 1 }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Patch(member, new { }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Patch($"{world.Base}/members/{world.Owner.UserId}", new { role = "Member" }), HttpStatusCode.BadRequest);
        AssertStatus(await world.Owner.Patch($"{world.Base}/members/{Guid.NewGuid()}", new { role = "Member" }), HttpStatusCode.NotFound);

        AssertStatus(await world.Owner.Patch(member, new { role = "Admin" }), HttpStatusCode.NoContent);
        var members = await (await world.Owner.Get($"{world.Base}/members")).ReadAsync<List<MemberResponse>>();
        Assert.Equal(ServerRole.Admin, members.Single(m => m.UserId == world.Member.UserId).Role);
        Assert.Equal(ServerRole.Owner, members[0].Role);
    }

    [Fact]
    public async Task Expulsar_respeta_la_jerarquia()
    {
        var world = await World.CreateAsync(factory);
        var extra = await factory.CreateUserAsync();
        await factory.AddMemberAsync(world.ServerId, extra, ServerRole.Member);

        AssertStatus(await world.Member.Delete($"{world.Base}/members/{extra.UserId}"), HttpStatusCode.Forbidden);
        AssertStatus(await world.Outsider.Delete($"{world.Base}/members/{extra.UserId}"), HttpStatusCode.NotFound);
        AssertStatus(await world.Admin.Delete($"{world.Base}/members/{world.Owner.UserId}"), HttpStatusCode.Forbidden);
        AssertStatus(await world.Owner.Delete($"{world.Base}/members/{world.Owner.UserId}"), HttpStatusCode.BadRequest);
        AssertStatus(await world.Admin.Delete($"{world.Base}/members/{world.Admin.UserId}"), HttpStatusCode.BadRequest);
        AssertStatus(await world.Admin.Delete($"{world.Base}/members/{Guid.NewGuid()}"), HttpStatusCode.NotFound);

        AssertStatus(await world.Admin.Delete($"{world.Base}/members/{extra.UserId}"), HttpStatusCode.NoContent);
        AssertStatus(await extra.Get(world.Base), HttpStatusCode.NotFound);

        var otherAdmin = await factory.CreateUserAsync();
        await factory.AddMemberAsync(world.ServerId, otherAdmin, ServerRole.Admin);
        AssertStatus(await world.Admin.Delete($"{world.Base}/members/{otherAdmin.UserId}"), HttpStatusCode.Forbidden);
        AssertStatus(await world.Owner.Delete($"{world.Base}/members/{otherAdmin.UserId}"), HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData(Who.Owner, HttpStatusCode.Forbidden)]
    [InlineData(Who.Admin, HttpStatusCode.NoContent)]
    [InlineData(Who.Member, HttpStatusCode.NoContent)]
    [InlineData(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Abandonar_servidor_excepto_el_owner(Who who, HttpStatusCode expected)
    {
        var world = await World.CreateAsync(factory);
        var user = world.As(who);
        AssertStatus(await user.Delete($"{world.Base}/members/me"), expected);
        if (expected == HttpStatusCode.NoContent) AssertStatus(await user.Get(world.Base), HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(Who.Owner, HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [InlineData(Who.Admin, HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [InlineData(Who.Member, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData(Who.Outsider, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    public async Task Crear_listar_y_revocar_invitaciones_requiere_admin(
        Who who, HttpStatusCode create, HttpStatusCode list, HttpStatusCode revoke)
    {
        var world = await World.CreateAsync(factory);
        var existing = await world.CreateInviteAsync();
        var user = world.As(who);

        AssertStatus(await user.Post($"{world.Base}/invites", new { }), create);
        AssertStatus(await user.Get($"{world.Base}/invites"), list);
        AssertStatus(await user.Delete($"{world.Base}/invites/{existing.Id}"), revoke);
    }

    [Fact]
    public async Task Aceptar_invitacion_es_posible_para_cualquier_usuario_autenticado_y_no_para_anonimos()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync();

        AssertStatus(await factory.CreateAnonymous().PostAsync($"/api/invites/{invite.Code}/accept", null), HttpStatusCode.Unauthorized);

        var accepted = await world.Outsider.Post($"/api/invites/{invite.Code}/accept");
        AssertStatus(accepted, HttpStatusCode.OK);
        Assert.Equal(ServerRole.Member, (await accepted.ReadAsync<ServerResponse>()).Role);
        AssertStatus(await world.Outsider.Get(world.Base), HttpStatusCode.OK);

        AssertStatus(await world.Outsider.Post("/api/invites/no-existe/accept"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Los_miembros_no_exponen_correos()
    {
        var world = await World.CreateAsync(factory);
        var json = await (await world.Member.Get($"{world.Base}/members")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(world.Owner.Email, json);
        Assert.DoesNotContain(world.Member.Email, json);
        Assert.DoesNotContain("email", json.ToLowerInvariant());
        Assert.Contains("displayName", json);
    }
}
