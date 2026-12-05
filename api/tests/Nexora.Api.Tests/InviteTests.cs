using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Invites;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

public class InviteTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private Task SetExpiryAsync(Guid inviteId, DateTimeOffset expiresAt) =>
        factory.WithDbAsync(async db =>
            await db.Invites.Where(i => i.Id == inviteId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.ExpiresAt, (DateTimeOffset?)expiresAt)));

    private Task<int> UsesAsync(Guid inviteId) =>
        factory.WithDbAsync(db => db.Invites.Where(i => i.Id == inviteId).Select(i => i.Uses).SingleAsync());

    private static string NewEmail() => $"{Guid.NewGuid():N}@example.com";

    [Fact]
    public async Task El_codigo_es_aleatorio_y_largo()
    {
        var world = await World.CreateAsync(factory);
        var first = await world.CreateInviteAsync();
        var second = await world.CreateInviteAsync();
        Assert.NotEqual(first.Code, second.Code);
        Assert.True(first.Code.Length >= 22);
        Assert.Equal(world.Owner.UserId, first.CreatedBy);
    }

    [Fact]
    public async Task Crear_invitacion_valida_caducidad_y_maximo_de_usos()
    {
        var world = await World.CreateAsync(factory);
        var url = $"{world.Base}/invites";
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Owner.Post(url, new { expiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Owner.Post(url, new { expiresAt = DateTimeOffset.UtcNow.AddDays(400) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Owner.Post(url, new { maxUses = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Owner.Post(url, new { maxUses = 1001 })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await world.Owner.Post(url, new { expiresAt = DateTimeOffset.UtcNow.AddDays(1), maxUses = 10 })).StatusCode);
    }

    [Fact]
    public async Task Invitacion_caducada_no_se_puede_aceptar_ni_usar_para_registrarse()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { expiresAt = DateTimeOffset.UtcNow.AddDays(1) });
        await SetExpiryAsync(invite.Id, DateTimeOffset.UtcNow.AddMinutes(-5));

        Assert.Equal(HttpStatusCode.NotFound, (await world.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode);
        var register = await factory.CreateAnonymous().PostAsJsonAsync("/api/auth/register", new
        {
            email = NewEmail(), displayName = "Tarde", password = ApiFactory.TestPass, inviteCode = invite.Code,
        });
        Assert.Equal(HttpStatusCode.Forbidden, register.StatusCode);
        Assert.Equal(0, await UsesAsync(invite.Id));
    }

    [Fact]
    public async Task Invitacion_revocada_deja_de_funcionar()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await world.Admin.Delete($"{world.Base}/invites/{invite.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await world.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode);
        var list = await (await world.Owner.Get($"{world.Base}/invites")).ReadAsync<List<InviteResponse>>();
        Assert.DoesNotContain(list, i => i.Id == invite.Id);
    }

    [Fact]
    public async Task Limite_de_usos_se_agota_y_las_siguientes_aceptaciones_fallan()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 1 });
        var first = await factory.CreateUserAsync();
        var second = await factory.CreateUserAsync();

        Assert.Equal(HttpStatusCode.OK, (await first.Post($"/api/invites/{invite.Code}/accept")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await second.Post($"/api/invites/{invite.Code}/accept")).StatusCode);
        Assert.Equal(1, await UsesAsync(invite.Id));
    }

    [Fact]
    public async Task Aceptar_siendo_ya_miembro_no_consume_un_uso()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 3 });

        var joiner = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await joiner.Post($"/api/invites/{invite.Code}/accept")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await joiner.Post($"/api/invites/{invite.Code}/accept")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Owner.Post($"/api/invites/{invite.Code}/accept")).StatusCode);

        Assert.Equal(1, await UsesAsync(invite.Id));
        var members = await (await world.Owner.Get($"{world.Base}/members")).ReadAsync<List<MemberResponse>>();
        Assert.Equal(ServerRole.Owner, members.Single(m => m.UserId == world.Owner.UserId).Role);
    }

    [Fact]
    public async Task Mismo_usuario_aceptando_a_la_vez_con_un_solo_uso_recibe_200_en_ambas()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 1 });
        var joiner = await factory.CreateUserAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 2)
            .Select(_ => Task.Run(() => joiner.Post($"/api/invites/{invite.Code}/accept"))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, await UsesAsync(invite.Id));
        var members = await factory.WithDbAsync(db =>
            db.Members.CountAsync(x => x.ServerId == world.ServerId && x.UserId == joiner.UserId));
        Assert.Equal(1, members);
    }

    [Fact]
    public async Task Aceptaciones_concurrentes_respetan_el_limite_de_usos()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 3 });
        var joiners = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => factory.CreateUserAsync()));

        var responses = await Task.WhenAll(joiners.Select(j => j.Post($"/api/invites/{invite.Code}/accept")));

        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.NotFound));
        Assert.Equal(3, await UsesAsync(invite.Id));
        var members = await (await world.Owner.Get($"{world.Base}/members")).ReadAsync<List<MemberResponse>>();
        Assert.Equal(3 + 3, members.Count); // Owner, Admin y Member del mundo, más 3 nuevos.
    }

    [Fact]
    public async Task Registros_concurrentes_con_la_misma_invitacion_respetan_el_limite_de_usos()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 2 });
        var http = factory.CreateAnonymous();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            http.PostAsJsonAsync("/api/auth/register", new
            {
                email = NewEmail(), displayName = "Concurrente", password = ApiFactory.TestPass, inviteCode = invite.Code,
            })));

        Assert.Equal(2, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Forbidden));
        Assert.Equal(2, await UsesAsync(invite.Id));
    }

    [Fact]
    public async Task Aceptaciones_concurrentes_del_mismo_usuario_consumen_un_solo_uso()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 5 });
        var joiner = await factory.CreateUserAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => joiner.Post($"/api/invites/{invite.Code}/accept")));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, await UsesAsync(invite.Id));
    }
}
