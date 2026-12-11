using System.Net;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

/// <summary>Un administrador de un servidor no puede tocar recursos de otro aunque conozca sus IDs.</summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(IsolationTests))]
[ParallelGroup(Tandas.T3)]
public class IsolationTests(ApiFactory factory)
{
    [Test]
    public async Task Recursos_anidados_de_otro_servidor_son_inaccesibles()
    {
        var a = await World.CreateAsync(factory);
        var b = await World.CreateAsync(factory);
        var channelOfB = await b.CreateChannelAsync();
        var inviteOfB = await b.CreateInviteAsync();

        await Assert.That((await a.Owner.Get(b.Base)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await a.Owner.Get($"{b.Base}/channels")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        // Rutas de A con IDs de B: siempre 404 y nada cambia.
        await Assert.That((await a.Owner.Patch($"{a.Base}/channels/{channelOfB.Id}", new { name = "hackeado" })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await a.Owner.Delete($"{a.Base}/channels/{channelOfB.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await a.Owner.Delete($"{a.Base}/invites/{inviteOfB.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await a.Owner.Delete($"{a.Base}/members/{b.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await a.Owner.Patch($"{a.Base}/members/{b.Member.UserId}", new { role = "Admin" })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        await Assert.That(await factory.WithDbAsync(db => db.Channels.Where(c => c.Id == channelOfB.Id).Select(c => c.Name).SingleAsync())).IsEqualTo("voz");
        await Assert.That(await factory.WithDbAsync(db => db.Invites.AnyAsync(i => i.Id == inviteOfB.Id))).IsTrue();
        await Assert.That(await factory.WithDbAsync(db => db.Members.AnyAsync(m => m.ServerId == b.ServerId && m.UserId == b.Member.UserId))).IsTrue();
    }

    [Test]
    public async Task Los_listados_no_mezclan_datos_de_otros_servidores()
    {
        var a = await World.CreateAsync(factory);
        var b = await World.CreateAsync(factory);
        await b.CreateChannelAsync("solo-en-b");

        var channels = await (await a.Owner.Get($"{a.Base}/channels")).Content.ReadAsStringAsync();
        await Assert.That(channels).DoesNotContain("solo-en-b");
        var members = await (await a.Owner.Get($"{a.Base}/members")).Content.ReadAsStringAsync();
        await Assert.That(members).DoesNotContain(b.Member.UserId.ToString());
    }
}
