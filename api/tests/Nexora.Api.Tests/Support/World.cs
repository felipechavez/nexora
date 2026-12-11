using System.Net;
using Nexora.Api.Channels;
using Nexora.Api.Invites;
using Nexora.Api.Servers;

namespace Nexora.Api.Tests.Support;

public enum Who { Owner, Admin, Member, Outsider }

/// <summary>Un servidor con un usuario por rol más uno ajeno al servidor.</summary>
public sealed class World
{
    public required ApiFactory Factory { get; init; }
    public required Session Owner { get; init; }
    public required Session Admin { get; init; }
    public required Session Member { get; init; }
    public required Session Outsider { get; init; }
    public required Guid ServerId { get; init; }
    public required Guid GeneralChannelId { get; init; }

    public string Base => $"/api/servers/{ServerId}";

    public Session As(Who who) => who switch
    {
        Who.Owner => Owner, Who.Admin => Admin, Who.Member => Member, _ => Outsider,
    };

    public static async Task<World> CreateAsync(ApiFactory factory)
    {
        var owner = await factory.CreateUserAsync("Propietaria");
        var admin = await factory.CreateUserAsync("Admin");
        var member = await factory.CreateUserAsync("Miembro");
        var outsider = await factory.CreateUserAsync("Ajeno");

        var created = await owner.Post("/api/servers", new { name = "Comunidad" });
        await Assert.That(created.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var server = await created.ReadAsync<ServerResponse>();

        await factory.AddMemberAsync(server.Id, admin, ServerRole.Admin);
        await factory.AddMemberAsync(server.Id, member, ServerRole.Member);

        var channels = await (await owner.Get($"/api/servers/{server.Id}/channels")).ReadAsync<List<ChannelResponse>>();
        return new World
        {
            Factory = factory, Owner = owner, Admin = admin, Member = member, Outsider = outsider,
            ServerId = server.Id, GeneralChannelId = channels.Single().Id,
        };
    }

    public async Task<ChannelResponse> CreateChannelAsync(string name = "voz", string type = "Voice")
    {
        var response = await Owner.Post($"{Base}/channels", new { name, type });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        return await response.ReadAsync<ChannelResponse>();
    }

    public async Task<InviteResponse> CreateInviteAsync(object? body = null)
    {
        var response = await Owner.Post($"{Base}/invites", body);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        return await response.ReadAsync<InviteResponse>();
    }
}
