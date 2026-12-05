using Microsoft.EntityFrameworkCore;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Servers;

namespace Nexora.Api.Channels;

public sealed record CreateChannelRequest(string? Name, ChannelType? Type, int? Position);
public sealed record UpdateChannelRequest(string? Name, int? Position);
public sealed record ChannelResponse(Guid Id, Guid ServerId, string Name, ChannelType Type, int Position);

public static class ChannelEndpoints
{
    private const int MaxPosition = 10_000;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/servers/{serverId:guid}/channels").RequireAuthorization();
        group.MapGet("", List);
        group.MapPost("", Create);
        group.MapPatch("/{channelId:guid}", Update);
        group.MapDelete("/{channelId:guid}", Delete);
    }

    private static ChannelResponse ToResponse(Channel c) => new(c.Id, c.ServerId, c.Name, c.Type, c.Position);

    private static async Task<IResult> List(
        Guid serverId, NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Member, ct);
        if (error is not null) return error;

        var channels = await db.Channels.AsNoTracking().Where(c => c.ServerId == serverId)
            .OrderBy(c => c.Position).ThenBy(c => c.Name).ThenBy(c => c.Id).ToListAsync(ct);
        return Results.Ok(channels.Select(ToResponse));
    }

    private static async Task<IResult> Create(
        Guid serverId, CreateChannelRequest request, NexoraDbContext db,
        System.Security.Claims.ClaimsPrincipal principal, TimeProvider time, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var errors = new ValidationErrors();
        var name = errors.Name("name", request.Name, 100);
        if (request.Type is null || !Enum.IsDefined(request.Type.Value))
            errors.Add("type", "El tipo debe ser Text o Voice.");
        if (request.Position is < 0 or > MaxPosition)
            errors.Add("position", $"La posición debe estar entre 0 y {MaxPosition}.");
        if (errors.Any) return errors.ToResult();

        var position = request.Position ??
            (await db.Channels.Where(c => c.ServerId == serverId).MaxAsync(c => (int?)c.Position, ct) ?? -1) + 1;
        var channel = new Channel
        {
            Id = Guid.NewGuid(), ServerId = serverId, Name = name, Type = request.Type!.Value,
            Position = Math.Min(position, MaxPosition), CreatedAt = time.GetUtcNow(),
        };
        db.Channels.Add(channel);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/servers/{serverId}/channels/{channel.Id}", ToResponse(channel));
    }

    private static async Task<IResult> Update(
        Guid serverId, Guid channelId, UpdateChannelRequest request, NexoraDbContext db,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var errors = new ValidationErrors();
        var name = request.Name is null ? null : errors.Name("name", request.Name, 100);
        if (request.Position is < 0 or > MaxPosition)
            errors.Add("position", $"La posición debe estar entre 0 y {MaxPosition}.");
        if (errors.Any) return errors.ToResult();

        // Siempre se filtra también por servidor: un canal de otro servidor es inaccesible.
        var channel = await db.Channels.FirstOrDefaultAsync(c => c.Id == channelId && c.ServerId == serverId, ct);
        if (channel is null) return ApiResults.NotFound("El canal no existe.");

        if (name is not null) channel.Name = name;
        if (request.Position is not null) channel.Position = request.Position.Value;
        await db.SaveChangesAsync(ct);
        return Results.Ok(ToResponse(channel));
    }

    private static async Task<IResult> Delete(
        Guid serverId, Guid channelId, NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var deleted = await db.Channels.Where(c => c.Id == channelId && c.ServerId == serverId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? ApiResults.NotFound("El canal no existe.") : Results.NoContent();
    }
}
