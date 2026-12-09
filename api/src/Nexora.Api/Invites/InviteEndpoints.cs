using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;
using Npgsql;

namespace Nexora.Api.Invites;

public sealed record CreateInviteRequest(DateTimeOffset? ExpiresAt, int? MaxUses);
public sealed record InviteResponse(
    Guid Id, string Code, Guid ServerId, Guid CreatedBy, DateTimeOffset? ExpiresAt, int? MaxUses, int Uses, DateTimeOffset CreatedAt);

public static class InviteEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/servers/{serverId:guid}/invites").RequireAuthorization();
        group.MapPost("", Create);
        group.MapGet("", List);
        group.MapDelete("/{inviteId:guid}", Revoke);

        app.MapPost("/api/invites/{code}/accept", Accept).RequireAuthorization();
    }

    private static InviteResponse ToResponse(Invite i) =>
        new(i.Id, i.Code, i.ServerId, i.CreatedById, i.ExpiresAt, i.MaxUses, i.Uses, i.CreatedAt);

    /// <summary>
    /// Consume un uso de la invitación con un UPDATE condicional atómico: el límite de usos
    /// se respeta aunque haya aceptaciones concurrentes. Devuelve el servidor, o null si no es válida.
    /// </summary>
    internal static async Task<Guid?> ConsumeAsync(NexoraDbContext db, string code, DateTimeOffset now, CancellationToken ct)
    {
        var invite = await db.Invites.AsNoTracking().Where(i => i.Code == code)
            .Select(i => new { i.Id, i.ServerId }).FirstOrDefaultAsync(ct);
        if (invite is null) return null;

        var rows = await db.Invites
            .Where(i => i.Id == invite.Id
                && (i.ExpiresAt == null || i.ExpiresAt > now)
                && (i.MaxUses == null || i.Uses < i.MaxUses))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Uses, i => i.Uses + 1), ct);
        return rows == 1 ? invite.ServerId : null;
    }

    private static async Task<IResult> Create(
        Guid serverId, CreateInviteRequest request, NexoraDbContext db,
        System.Security.Claims.ClaimsPrincipal principal, TimeProvider time, CancellationToken ct)
    {
        var (member, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var now = time.GetUtcNow();
        var errors = new ValidationErrors();
        if (request.ExpiresAt is { } expires && (expires <= now || expires > now.AddDays(365)))
            errors.Add("expiresAt", "La caducidad debe ser futura y de como máximo 365 días.");
        if (request.MaxUses is < 1 or > 1000)
            errors.Add("maxUses", "El máximo de usos debe estar entre 1 y 1000.");
        if (errors.Any) return errors.ToResult();

        var invite = new Invite
        {
            Id = Guid.NewGuid(),
            Code = TokenService.Base64Url(RandomNumberGenerator.GetBytes(16)),
            ServerId = serverId,
            CreatedById = member!.UserId,
            ExpiresAt = request.ExpiresAt?.ToUniversalTime(),
            MaxUses = request.MaxUses,
            CreatedAt = now,
        };
        db.Invites.Add(invite);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/servers/{serverId}/invites/{invite.Id}", ToResponse(invite));
    }

    private static async Task<IResult> List(
        Guid serverId, NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var invites = await db.Invites.AsNoTracking().Where(i => i.ServerId == serverId)
            .OrderByDescending(i => i.CreatedAt).ThenBy(i => i.Id).ToListAsync(ct);
        return Results.Ok(invites.Select(ToResponse));
    }

    private static async Task<IResult> Revoke(
        Guid serverId, Guid inviteId, NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var deleted = await db.Invites.Where(i => i.Id == inviteId && i.ServerId == serverId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? ApiResults.NotFound("La invitación no existe.") : Results.NoContent();
    }

    private static async Task<IResult> Accept(
        string code, NexoraDbContext db, RealtimeNotifier notifier,
        System.Security.Claims.ClaimsPrincipal principal, TimeProvider time, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var now = time.GetUtcNow();
        var invalid = ApiResults.NotFound("La invitación no es válida o ha caducado.");
        if (code.Length > 64) return invalid;

        var serverId = await db.Invites.AsNoTracking().Where(i => i.Code == code)
            .Select(i => (Guid?)i.ServerId).FirstOrDefaultAsync(ct);
        if (serverId is null) return invalid;

        // Quien ya es miembro no consume un uso.
        if (await db.Members.AnyAsync(m => m.ServerId == serverId && m.UserId == userId, ct))
            return await ServerResultAsync(db, serverId.Value, userId, ct);

        // Veto: se rechaza ANTES de consumir el uso de la invitación.
        if (await db.ServerBans.AnyAsync(b => b.ServerId == serverId && b.UserId == userId, ct))
            return ApiResults.Forbidden("No puedes unirte a este servidor.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await ConsumeAsync(db, code, now, ct) is null)
        {
            // Si una aceptación concurrente del mismo usuario agotó el uso, ya es miembro: respuesta «ya miembro».
            // El UPDATE bloquea la fila hasta que la otra transacción termina, así que aquí ya vemos su resultado.
            if (await db.Members.AnyAsync(m => m.ServerId == serverId && m.UserId == userId, ct))
                return await ServerResultAsync(db, serverId.Value, userId, ct);
            return invalid;
        }

        db.Members.Add(new Member { ServerId = serverId.Value, UserId = userId, Role = ServerRole.Member, JoinedAt = now });
        var joined = false;
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            joined = true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Aceptación concurrente del mismo usuario: se revierte el uso y se responde como «ya miembro».
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
        }
        if (joined) await AnnounceJoinAsync(db, notifier, serverId.Value, userId, now, ct);
        return await ServerResultAsync(db, serverId.Value, userId, ct);
    }

    /// <summary>Añade las conexiones abiertas del usuario al grupo del servidor y avisa a sus miembros.</summary>
    internal static async Task AnnounceJoinAsync(
        NexoraDbContext db, RealtimeNotifier notifier, Guid serverId, Guid userId, DateTimeOffset joinedAt, CancellationToken ct)
    {
        var profile = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.DisplayName, u.AvatarId }).FirstAsync(ct);
        await notifier.UserJoinedServerAsync(userId, serverId);
        await notifier.PublishAsync(serverId, ChatEvents.MemberJoined,
            new MemberJoinedEvent(serverId, new MemberResponse(userId, profile.DisplayName, ServerRole.Member, joinedAt, profile.AvatarId)));
    }

    private static async Task<IResult> ServerResultAsync(NexoraDbContext db, Guid serverId, Guid userId, CancellationToken ct)
    {
        var result = await db.Members.AsNoTracking().Where(m => m.ServerId == serverId && m.UserId == userId)
            .Join(db.Servers, m => m.ServerId, s => s.Id, (m, s) => new { s, m.Role }).FirstOrDefaultAsync(ct);
        return result is null ? ApiResults.NotFound("El servidor no existe.") : Results.Ok(ServerEndpoints.ToResponse(result.s, result.Role));
    }
}
