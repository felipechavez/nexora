using Microsoft.EntityFrameworkCore;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Moderation;
using Nexora.Api.Realtime;
using Nexora.Api.Voice;

namespace Nexora.Api.Servers;

public sealed record ChangeRoleRequest(ServerRole? Role);
public sealed record MemberResponse(Guid UserId, string DisplayName, ServerRole Role, DateTimeOffset JoinedAt, Guid? AvatarId = null, bool Online = false);

public static class MemberEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/servers/{serverId:guid}/members").RequireAuthorization();
        group.MapGet("", List);
        group.MapDelete("/me", Leave);
        group.MapPatch("/{userId:guid}", ChangeRole);
        group.MapDelete("/{userId:guid}", Kick);
    }

    private static async Task<IResult> List(
        Guid serverId, NexoraDbContext db, RealtimeState state, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Member, ct);
        if (error is not null) return error;

        // Solo id, nombre visible y rol: nunca el correo de otros usuarios.
        var members = await db.Members.AsNoTracking().Where(m => m.ServerId == serverId)
            .Select(m => new MemberResponse(m.UserId, m.User.DisplayName, m.Role, m.JoinedAt, m.User.AvatarId))
            .ToListAsync(ct);
        // Estado inicial de presencia; los cambios posteriores llegan por PresenceChanged.
        var online = await state.GetOnlineAsync(members.Select(m => m.UserId));
        // El rol se guarda como texto: se ordena en memoria (Owner, Admin, Member).
        return Results.Ok(members.Select(m => m with { Online = online.Contains(m.UserId) })
            .OrderByDescending(m => m.Role).ThenBy(m => m.DisplayName).ThenBy(m => m.UserId));
    }

    private static async Task<IResult> ChangeRole(
        Guid serverId, Guid userId, ChangeRoleRequest request, NexoraDbContext db, RealtimeNotifier notifier,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Owner, ct);
        if (error is not null) return error;

        if (request.Role is not (ServerRole.Admin or ServerRole.Member))
        {
            var errors = new ValidationErrors();
            errors.Add("role", "El rol debe ser Admin o Member.");
            return errors.ToResult();
        }

        var target = await db.Members.FirstOrDefaultAsync(m => m.ServerId == serverId && m.UserId == userId, ct);
        if (target is null) return ApiResults.NotFound("El miembro no existe.");
        if (target.Role == ServerRole.Owner) return ApiResults.BadRequest("No se puede cambiar el rol del propietario.");

        target.Role = request.Role.Value;
        await db.SaveChangesAsync(ct);
        await notifier.PublishAsync(serverId, ChatEvents.MemberRoleChanged, new MemberRoleChangedEvent(serverId, userId, target.Role));
        return Results.NoContent();
    }

    internal static MembershipRevocation Revocation(Guid userId, Guid serverId, TimeProvider time) =>
        new() { Id = Guid.NewGuid(), UserId = userId, ServerId = serverId, RevokedAt = time.GetUtcNow() };

    /// <summary>
    /// Deja en el contexto, para guardarlo en UNA transacción, todo lo que implica expulsar a un miembro: el borrado de la
    /// membresía, su revocación y la salida de las salas de voz. Lo comparten la expulsión y el veto.
    /// </summary>
    internal static VoiceCleanup StageExpulsion(NexoraDbContext db, Member target, TimeProvider time)
    {
        db.Members.Remove(target);
        db.MembershipRevocations.Add(Revocation(target.UserId, target.ServerId, time));
        var cleanup = VoiceCleanup.RemoveUser(target.ServerId, target.UserId, null, time);
        db.VoiceCleanups.Add(cleanup);
        return cleanup;
    }

    private static async Task<IResult> Kick(
        Guid serverId, Guid userId, NexoraDbContext db, RealtimeNotifier notifier, VoiceCleanupService voice, TimeProvider time,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (caller, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        if (userId == principal.GetUserId())
            return ApiResults.BadRequest("No puedes expulsarte a ti mismo; usa abandonar el servidor.");

        var target = await db.Members.FirstOrDefaultAsync(m => m.ServerId == serverId && m.UserId == userId, ct);
        if (target is null) return ApiResults.NotFound("El miembro no existe.");

        // El Owner expulsa a cualquiera; un Admin solo a Member.
        if (caller!.Role != ServerRole.Owner && target.Role != ServerRole.Member)
            return ApiResults.Forbidden();

        var cleanup = StageExpulsion(db, target, time); // un solo SaveChanges: borrado, revocación, voz y registro
        ModerationSupport.Log(db, time, serverId, caller.UserId, ModerationActionType.Kick, userId);
        await db.SaveChangesAsync(ct);
        await notifier.MemberLeftAsync(serverId, userId, notifyUser: true);
        await voice.TryNowAsync([cleanup]);
        return Results.NoContent();
    }

    private static async Task<IResult> Leave(
        Guid serverId, NexoraDbContext db, RealtimeNotifier notifier, VoiceCleanupService voice, TimeProvider time,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (member, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Member, ct);
        if (error is not null) return error;
        if (member!.Role == ServerRole.Owner)
            return ApiResults.Forbidden("El propietario no puede abandonar el servidor.");

        var cleanup = VoiceCleanup.RemoveUser(serverId, member.UserId, null, time);
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Members.Where(m => m.ServerId == serverId && m.UserId == member.UserId).ExecuteDeleteAsync(ct);
            db.MembershipRevocations.Add(Revocation(member.UserId, serverId, time));
            db.VoiceCleanups.Add(cleanup);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        await notifier.MemberLeftAsync(serverId, member.UserId, notifyUser: false);
        await voice.TryNowAsync([cleanup]);
        return Results.NoContent();
    }
}
