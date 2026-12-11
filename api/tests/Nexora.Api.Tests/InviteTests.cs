using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Invites;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(InviteTests))]
[ParallelGroup(Tandas.T1)]
public class InviteTests(ApiFactory factory)
{
    private Task SetExpiryAsync(Guid inviteId, DateTimeOffset expiresAt) =>
        factory.WithDbAsync(async db =>
            await db.Invites.Where(i => i.Id == inviteId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.ExpiresAt, (DateTimeOffset?)expiresAt)));

    private Task<int> UsesAsync(Guid inviteId) =>
        factory.WithDbAsync(db => db.Invites.Where(i => i.Id == inviteId).Select(i => i.Uses).SingleAsync());

    private static string NewEmail() => $"{Guid.NewGuid():N}@example.com";

    [Test]
    public async Task El_codigo_es_aleatorio_y_largo()
    {
        var world = await World.CreateAsync(factory);
        var first = await world.CreateInviteAsync();
        var second = await world.CreateInviteAsync();
        await Assert.That(second.Code).IsNotEqualTo(first.Code);
        await Assert.That(first.Code.Length >= 22).IsTrue();
        await Assert.That(first.CreatedBy).IsEqualTo(world.Owner.UserId);
    }

    [Test]
    public async Task Crear_invitacion_valida_caducidad_y_maximo_de_usos()
    {
        var world = await World.CreateAsync(factory);
        var url = $"{world.Base}/invites";
        await Assert.That((await world.Owner.Post(url, new { expiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await world.Owner.Post(url, new { expiresAt = DateTimeOffset.UtcNow.AddDays(400) })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await world.Owner.Post(url, new { maxUses = 0 })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await world.Owner.Post(url, new { maxUses = 1001 })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await world.Owner.Post(url, new { expiresAt = DateTimeOffset.UtcNow.AddDays(1), maxUses = 10 })).StatusCode).IsEqualTo(HttpStatusCode.Created);
    }

    [Test]
    public async Task Invitacion_caducada_no_se_puede_aceptar_ni_usar_para_registrarse()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { expiresAt = DateTimeOffset.UtcNow.AddDays(1) });
        await SetExpiryAsync(invite.Id, DateTimeOffset.UtcNow.AddMinutes(-5));

        await Assert.That((await world.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        var register = await factory.CreateAnonymous().PostAsJsonAsync("/api/auth/register", new
        {
            email = NewEmail(), displayName = "Tarde", password = ApiFactory.TestPass, inviteCode = invite.Code,
        });
        await Assert.That(register.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(await UsesAsync(invite.Id)).IsEqualTo(0);
    }

    [Test]
    public async Task Invitacion_revocada_deja_de_funcionar()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync();
        await Assert.That((await world.Admin.Delete($"{world.Base}/invites/{invite.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        await Assert.That((await world.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        var list = await (await world.Owner.Get($"{world.Base}/invites")).ReadAsync<List<InviteResponse>>();
        await Assert.That(list).DoesNotContain(i => i.Id == invite.Id);
    }

    [Test]
    public async Task Limite_de_usos_se_agota_y_las_siguientes_aceptaciones_fallan()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 1 });
        var first = await factory.CreateUserAsync();
        var second = await factory.CreateUserAsync();

        await Assert.That((await first.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await second.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(await UsesAsync(invite.Id)).IsEqualTo(1);
    }

    [Test]
    public async Task Aceptar_siendo_ya_miembro_no_consume_un_uso()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 3 });

        var joiner = await factory.CreateUserAsync();
        await Assert.That((await joiner.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await joiner.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await world.Owner.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);

        await Assert.That(await UsesAsync(invite.Id)).IsEqualTo(1);
        var members = await (await world.Owner.Get($"{world.Base}/members")).ReadAsync<List<MemberResponse>>();
        await Assert.That(members.Single(m => m.UserId == world.Owner.UserId).Role).IsEqualTo(ServerRole.Owner);
    }

    [Test]
    public async Task Mismo_usuario_aceptando_a_la_vez_con_un_solo_uso_recibe_200_en_ambas()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 1 });
        var joiner = await factory.CreateUserAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 2)
            .Select(_ => Task.Run(() => joiner.Post($"/api/invites/{invite.Code}/accept"))));

        foreach (var r in responses) await Assert.That(r.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await UsesAsync(invite.Id)).IsEqualTo(1);
        var members = await factory.WithDbAsync(db =>
            db.Members.CountAsync(x => x.ServerId == world.ServerId && x.UserId == joiner.UserId));
        await Assert.That(members).IsEqualTo(1);
    }

    [Test]
    public async Task Aceptaciones_concurrentes_respetan_el_limite_de_usos()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 3 });
        var joiners = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => factory.CreateUserAsync()));

        var responses = await Task.WhenAll(joiners.Select(j => j.Post($"/api/invites/{invite.Code}/accept")));

        await Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.OK)).IsEqualTo(3);
        await Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.NotFound)).IsEqualTo(7);
        await Assert.That(await UsesAsync(invite.Id)).IsEqualTo(3);
        var members = await (await world.Owner.Get($"{world.Base}/members")).ReadAsync<List<MemberResponse>>();
        await Assert.That(members.Count).IsEqualTo(3 + 3); // Owner, Admin y Member del mundo, más 3 nuevos.
    }

    [Test]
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

        await Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.Created)).IsEqualTo(2);
        await Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.Forbidden)).IsEqualTo(4);
        await Assert.That(await UsesAsync(invite.Id)).IsEqualTo(2);
    }

    [Test]
    public async Task Aceptaciones_concurrentes_del_mismo_usuario_consumen_un_solo_uso()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 5 });
        var joiner = await factory.CreateUserAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => joiner.Post($"/api/invites/{invite.Code}/accept")));

        foreach (var r in responses) await Assert.That(r.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await UsesAsync(invite.Id)).IsEqualTo(1);
    }
}
