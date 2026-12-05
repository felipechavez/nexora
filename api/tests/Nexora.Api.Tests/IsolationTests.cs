using System.Net;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

/// <summary>Un administrador de un servidor no puede tocar recursos de otro aunque conozca sus IDs.</summary>
public class IsolationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Recursos_anidados_de_otro_servidor_son_inaccesibles()
    {
        var a = await World.CreateAsync(factory);
        var b = await World.CreateAsync(factory);
        var channelOfB = await b.CreateChannelAsync();
        var inviteOfB = await b.CreateInviteAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await a.Owner.Get(b.Base)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Owner.Get($"{b.Base}/channels")).StatusCode);

        // Rutas de A con IDs de B: siempre 404 y nada cambia.
        Assert.Equal(HttpStatusCode.NotFound,
            (await a.Owner.Patch($"{a.Base}/channels/{channelOfB.Id}", new { name = "hackeado" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Owner.Delete($"{a.Base}/channels/{channelOfB.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Owner.Delete($"{a.Base}/invites/{inviteOfB.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Owner.Delete($"{a.Base}/members/{b.Member.UserId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await a.Owner.Patch($"{a.Base}/members/{b.Member.UserId}", new { role = "Admin" })).StatusCode);

        Assert.Equal("voz", await factory.WithDbAsync(db => db.Channels.Where(c => c.Id == channelOfB.Id).Select(c => c.Name).SingleAsync()));
        Assert.True(await factory.WithDbAsync(db => db.Invites.AnyAsync(i => i.Id == inviteOfB.Id)));
        Assert.True(await factory.WithDbAsync(db => db.Members.AnyAsync(m => m.ServerId == b.ServerId && m.UserId == b.Member.UserId)));
    }

    [Fact]
    public async Task Los_listados_no_mezclan_datos_de_otros_servidores()
    {
        var a = await World.CreateAsync(factory);
        var b = await World.CreateAsync(factory);
        await b.CreateChannelAsync("solo-en-b");

        var channels = await (await a.Owner.Get($"{a.Base}/channels")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("solo-en-b", channels);
        var members = await (await a.Owner.Get($"{a.Base}/members")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(b.Member.UserId.ToString(), members);
    }
}
