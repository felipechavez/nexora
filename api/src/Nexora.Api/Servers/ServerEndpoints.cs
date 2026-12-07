using Microsoft.EntityFrameworkCore;
using Nexora.Api.Channels;
using Nexora.Api.Common;
using Nexora.Api.Attachments;
using Nexora.Api.Data;
using Nexora.Api.Realtime;
using Nexora.Api.Voice;

namespace Nexora.Api.Servers;

public sealed record ServerRequest(string? Name);
public sealed record ServerResponse(Guid Id, string Name, DateTimeOffset CreatedAt, ServerRole Role);

public static class ServerEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/servers").RequireAuthorization();
        group.MapPost("", Create);
        group.MapGet("", ListMine);
        group.MapGet("/{serverId:guid}", Get);
        group.MapPatch("/{serverId:guid}", Rename);
        group.MapDelete("/{serverId:guid}", Delete);
    }

    internal static ServerResponse ToResponse(Server s, ServerRole role) => new(s.Id, s.Name, s.CreatedAt, role);

    private static async Task<IResult> Create(
        ServerRequest request, NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal,
        TimeProvider time, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        var name = errors.Name("name", request.Name, 100);
        if (errors.Any) return errors.ToResult();

        var now = time.GetUtcNow();
        var server = new Server { Id = Guid.NewGuid(), Name = name, CreatedAt = now };
        db.Servers.Add(server);
        db.Members.Add(new Member { ServerId = server.Id, UserId = principal.GetUserId(), Role = ServerRole.Owner, JoinedAt = now });
        db.Channels.Add(new Channel
        {
            Id = Guid.NewGuid(), ServerId = server.Id, Name = "general", Type = ChannelType.Text, Position = 0, CreatedAt = now,
        });
        await db.SaveChangesAsync(ct);

        return Results.Created($"/api/servers/{server.Id}", ToResponse(server, ServerRole.Owner));
    }

    private static async Task<IResult> ListMine(
        NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var servers = await db.Members.AsNoTracking()
            .Where(m => m.UserId == userId)
            .Join(db.Servers, m => m.ServerId, s => s.Id, (m, s) => new { s, m.Role })
            .OrderBy(x => x.s.Name).ThenBy(x => x.s.Id)
            .ToListAsync(ct);
        return Results.Ok(servers.Select(x => ToResponse(x.s, x.Role)));
    }

    private static async Task<IResult> Get(
        Guid serverId, NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (member, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Member, ct);
        if (error is not null) return error;
        var server = await db.Servers.AsNoTracking().FirstAsync(s => s.Id == serverId, ct);
        return Results.Ok(ToResponse(server, member!.Role));
    }

    private static async Task<IResult> Rename(
        Guid serverId, ServerRequest request, NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (member, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var errors = new ValidationErrors();
        var name = errors.Name("name", request.Name, 100);
        if (errors.Any) return errors.ToResult();

        var server = await db.Servers.FirstAsync(s => s.Id == serverId, ct);
        server.Name = name;
        await db.SaveChangesAsync(ct);
        return Results.Ok(ToResponse(server, member!.Role));
    }

    private static async Task<IResult> Delete(
        Guid serverId, NexoraDbContext db, RealtimeNotifier notifier, VoiceCleanupService voice, TimeProvider time,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Owner, ct);
        if (error is not null) return error;

        var memberIds = await db.Members.AsNoTracking().Where(m => m.ServerId == serverId).Select(m => m.UserId).ToListAsync(ct);
        var voiceChannels = await db.Channels.AsNoTracking().Where(c => c.ServerId == serverId && c.Type == ChannelType.Voice)
            .Select(c => c.Id).ToListAsync(ct);
        var cleanups = voiceChannels.Select(id => VoiceCleanup.DeleteRoom(serverId, id, time)).ToList();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            db.MembershipRevocations.AddRange(memberIds.Select(id => MemberEndpoints.Revocation(id, serverId, time)));
            db.VoiceCleanups.AddRange(cleanups); // las salas de LiveKit se borran después (y se reintenta si falla)
            await db.SaveChangesAsync(ct);
            // Los objetos de S3 de todos sus canales se borran después, por el servicio de limpieza.
            await ObjectDeletionQueue.EnqueueAsync(db,
                db.Attachments.Where(a => db.Channels.Any(c => c.Id == a.ChannelId && c.ServerId == serverId)).Select(a => a.ObjectKey),
                time.GetUtcNow(), ct);
            await db.Servers.Where(s => s.Id == serverId).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
        }
        await notifier.ServerDeletedAsync(serverId, memberIds);
        await voice.TryNowAsync(cleanups);
        return Results.NoContent();
    }
}
