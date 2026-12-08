using Microsoft.EntityFrameworkCore;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Messages;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;
using Nexora.Api.Voice;

namespace Nexora.Api.Moderation;

public sealed record BanResponse(Guid UserId, string DisplayName, DateTimeOffset CreatedAt);

public sealed record ModerationActionResponse(
    Guid Id, ModerationActionType Action, Guid ActorId, string ActorName, Guid TargetUserId, string TargetName,
    Guid? MessageId, Guid? ChannelId, DateTimeOffset CreatedAt);

/// <summary>Página del registro de moderación: de la más nueva a la más antigua. <c>hasMore</c> indica que hay acciones anteriores.</summary>
public sealed record ModerationLogPage(IReadOnlyList<ModerationActionResponse> Items, bool HasMore);

internal static class ModerationSupport
{
    /// <summary>Añade al contexto (para guardarla en la misma transacción que la acción) una entrada del registro. Solo IDs.</summary>
    public static void Log(
        NexoraDbContext db, TimeProvider time, Guid serverId, Guid actorId, ModerationActionType action,
        Guid targetUserId, Guid? messageId = null, Guid? channelId = null) =>
        db.ModerationActions.Add(new ModerationAction
        {
            Id = MessageSupport.NextId(time), ServerId = serverId, ActorId = actorId, Action = action,
            TargetUserId = targetUserId, MessageId = messageId, ChannelId = channelId, CreatedAt = time.GetUtcNow(),
        });

    /// <summary>El Owner modera a cualquiera; un Admin solo a un Member. (Moderarse a uno mismo se comprueba antes.)</summary>
    public static bool CanModerate(Member caller, Member target) =>
        caller.Role == ServerRole.Owner || target.Role == ServerRole.Member;
}

/// <summary>
/// Moderación básica: vetos, silencio de servidor en voz, desconexión, corte de pantalla y registro. Todo exige Admin u Owner del
/// servidor, con la jerarquía de la expulsión: un Admin solo modera a un Member, el Owner a todos, y nadie al Owner ni a sí mismo.
/// </summary>
public static class ModerationEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/servers/{serverId:guid}").RequireAuthorization();
        group.MapGet("/bans", ListBans);
        group.MapPut("/bans/{userId:guid}", Ban).RequireRateLimiting("message-edits");
        group.MapDelete("/bans/{userId:guid}", Unban).RequireRateLimiting("message-edits");
        group.MapPut("/voice/mutes/{userId:guid}", VoiceMute).RequireRateLimiting("voice-state");
        group.MapDelete("/voice/mutes/{userId:guid}", VoiceUnmute).RequireRateLimiting("voice-state");
        group.MapPost("/voice/{userId:guid}/disconnect", VoiceDisconnect).RequireRateLimiting("voice-state");
        group.MapPost("/voice/{userId:guid}/stop-screen", StopScreen).RequireRateLimiting("voice-state");
        group.MapGet("/moderation-log", ModerationLog);
    }

    private static async Task<IResult> ListBans(
        Guid serverId, NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var bans = await db.ServerBans.AsNoTracking().Where(b => b.ServerId == serverId)
            .Join(db.Users, b => b.UserId, u => u.Id, (b, u) => new { b.UserId, u.DisplayName, b.CreatedAt })
            .OrderByDescending(b => b.CreatedAt).ThenBy(b => b.UserId)
            .ToListAsync(ct);
        return Results.Ok(bans.Select(b => new BanResponse(b.UserId, b.DisplayName, b.CreatedAt)));
    }

    private static async Task<IResult> Ban(
        Guid serverId, Guid userId, NexoraDbContext db, RealtimeNotifier notifier, VoiceCleanupService voice, TimeProvider time,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (caller, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;
        if (userId == caller!.UserId) return ApiResults.BadRequest("No puedes vetarte a ti mismo.");
        if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) return ApiResults.NotFound("El usuario no existe.");

        var target = await db.Members.FirstOrDefaultAsync(m => m.ServerId == serverId && m.UserId == userId, ct);
        if (target is not null && !ModerationSupport.CanModerate(caller, target)) return ApiResults.Forbidden();

        var alreadyBanned = await db.ServerBans.AnyAsync(b => b.ServerId == serverId && b.UserId == userId, ct);
        if (alreadyBanned && target is null) return Results.NoContent(); // idempotente

        // Veto, expulsión (misma lógica que Kick: membresía, revocación y salida de voz) y registro en UNA transacción.
        VoiceCleanup? cleanup = null;
        if (!alreadyBanned)
            db.ServerBans.Add(new ServerBan { ServerId = serverId, UserId = userId, BannedById = caller.UserId, CreatedAt = time.GetUtcNow() });
        if (target is not null) cleanup = MemberEndpoints.StageExpulsion(db, target, time);
        ModerationSupport.Log(db, time, serverId, caller.UserId, ModerationActionType.Ban, userId);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Otro moderador vetó o expulsó a la vez: el resultado deseado ya se consiguió.
            db.ChangeTracker.Clear();
            if (await db.ServerBans.AnyAsync(b => b.ServerId == serverId && b.UserId == userId, ct)) return Results.NoContent();
            // El miembro salió o lo expulsaron a la vez (la transacción se revirtió sin veto): se pide repetir.
            return ApiResults.Conflict("La membresía cambió mientras se vetaba; inténtalo de nuevo.");
        }

        if (cleanup is not null)
        {
            await notifier.MemberLeftAsync(serverId, userId, notifyUser: true, banned: true);
            await voice.TryNowAsync([cleanup]);
        }
        return Results.NoContent();
    }

    private static async Task<IResult> Unban(
        Guid serverId, Guid userId, NexoraDbContext db, TimeProvider time,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (caller, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;
        if (userId == caller!.UserId) return ApiResults.BadRequest("No puedes moderarte a ti mismo.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var removed = await db.ServerBans.Where(b => b.ServerId == serverId && b.UserId == userId).ExecuteDeleteAsync(ct);
        if (removed > 0)
        {
            ModerationSupport.Log(db, time, serverId, caller.UserId, ModerationActionType.Unban, userId);
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.NoContent(); // idempotente: no vuelve a añadir al usuario al servidor
    }

    /// <summary>Comprobaciones comunes de las acciones de voz sobre otro usuario. Devuelve el miembro objetivo o el error.</summary>
    private static async Task<(Member? Caller, Member? Target, IResult? Error)> RequireVoiceTargetAsync(
        NexoraDbContext db, Guid serverId, Guid userId, System.Security.Claims.ClaimsPrincipal principal, bool targetMustBeMember,
        CancellationToken ct)
    {
        var (caller, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return (null, null, error);
        if (userId == caller!.UserId) return (null, null, ApiResults.BadRequest("No puedes moderarte a ti mismo."));

        var target = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.ServerId == serverId && m.UserId == userId, ct);
        if (target is null)
            return targetMustBeMember ? (null, null, ApiResults.NotFound("El miembro no existe.")) : (caller, null, null);
        if (!ModerationSupport.CanModerate(caller, target)) return (null, null, ApiResults.Forbidden());
        return (caller, target, null);
    }

    private static async Task<IResult> VoiceMute(
        Guid serverId, Guid userId, NexoraDbContext db, VoiceModerationService moderation, TimeProvider time,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (caller, _, error) = await RequireVoiceTargetAsync(db, serverId, userId, principal, targetMustBeMember: true, ct);
        if (error is not null) return error;

        if (!await db.VoiceMutes.AnyAsync(m => m.ServerId == serverId && m.UserId == userId, ct))
        {
            db.VoiceMutes.Add(new VoiceMute { ServerId = serverId, UserId = userId, MutedById = caller!.UserId, CreatedAt = time.GetUtcNow() });
            ModerationSupport.Log(db, time, serverId, caller.UserId, ModerationActionType.VoiceMute, userId);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                if (!await db.VoiceMutes.AnyAsync(m => m.ServerId == serverId && m.UserId == userId, ct)) throw; // carrera: ya existe
            }
        }
        // Siempre se reaplica en vivo: así un PUT repetido también corrige un fallo anterior de LiveKit.
        await moderation.ApplyServerMuteAsync(serverId, userId, muted: true);
        return Results.NoContent();
    }

    private static async Task<IResult> VoiceUnmute(
        Guid serverId, Guid userId, NexoraDbContext db, VoiceModerationService moderation, TimeProvider time,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        // Quien ya dejó el servidor conserva su silencio: se puede quitar aunque no sea miembro.
        var (caller, _, error) = await RequireVoiceTargetAsync(db, serverId, userId, principal, targetMustBeMember: false, ct);
        if (error is not null) return error;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var removed = await db.VoiceMutes.Where(m => m.ServerId == serverId && m.UserId == userId).ExecuteDeleteAsync(ct);
            if (removed > 0)
            {
                ModerationSupport.Log(db, time, serverId, caller!.UserId, ModerationActionType.VoiceUnmute, userId);
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        await moderation.ApplyServerMuteAsync(serverId, userId, muted: false);
        return Results.NoContent();
    }

    private static async Task<IResult> VoiceDisconnect(
        Guid serverId, Guid userId, NexoraDbContext db, VoiceModerationService moderation, VoiceCleanupService voice, TimeProvider time,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (caller, _, error) = await RequireVoiceTargetAsync(db, serverId, userId, principal, targetMustBeMember: true, ct);
        if (error is not null) return error;

        // Sin Redis no se sabe dónde está: se encola igualmente (sacarlo de una sala donde no está no es un error).
        try
        {
            if ((await moderation.ChannelsOfUserAsync(serverId, userId)).Count == 0)
                return ApiResults.Conflict("El usuario no está en un canal de voz de este servidor.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }

        // Por la outbox (forzada: el usuario sigue siendo miembro y sigue con su token vigente) para que sea fiable aunque LiveKit tarde.
        // El usuario puede volver a entrar pidiendo un token.
        var cleanup = VoiceCleanup.RemoveUser(serverId, userId, null, time, force: true);
        db.VoiceCleanups.Add(cleanup);
        ModerationSupport.Log(db, time, serverId, caller!.UserId, ModerationActionType.VoiceDisconnect, userId);
        await db.SaveChangesAsync(ct);
        await voice.TryNowAsync([cleanup]);
        return Results.NoContent();
    }

    private static async Task<IResult> StopScreen(
        Guid serverId, Guid userId, NexoraDbContext db, VoiceModerationService moderation, TimeProvider time,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (caller, _, error) = await RequireVoiceTargetAsync(db, serverId, userId, principal, targetMustBeMember: true, ct);
        if (error is not null) return error;

        switch (await moderation.StopScreenAsync(serverId, userId))
        {
            case VoiceModerationService.StopScreenResult.NotInVoice:
                return ApiResults.Conflict("El usuario no está en un canal de voz de este servidor.");
            case VoiceModerationService.StopScreenResult.Failed:
                // No hay estado persistido que lo reaplique: se informa para que el moderador repita la acción.
                return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Voz no disponible",
                    detail: "No se pudo cortar la pantalla compartida; inténtalo de nuevo.");
        }
        ModerationSupport.Log(db, time, serverId, caller!.UserId, ModerationActionType.VoiceStopScreen, userId);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ModerationLog(
        Guid serverId, Guid? before, int? limit, NexoraDbContext db,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Admin, ct);
        if (error is not null) return error;

        var take = limit ?? MessageEndpoints.DefaultLimit;
        if (take is < 1 or > MessageEndpoints.MaxLimit)
        {
            var errors = new ValidationErrors();
            errors.Add("limit", $"El límite debe estar entre 1 y {MessageEndpoints.MaxLimit}.");
            return errors.ToResult();
        }

        var query = db.ModerationActions.AsNoTracking().Where(a => a.ServerId == serverId);
        if (before is { } cursor) query = query.Where(a => a.Id.CompareTo(cursor) < 0);

        // Se pide uno más para saber si quedan acciones anteriores. Los nombres salen de Users: siguen ahí aunque ya no sean miembros.
        var rows = await query.OrderByDescending(a => a.Id).Take(take + 1)
            .Join(db.Users, a => a.ActorId, u => u.Id, (a, actor) => new { a, ActorName = actor.DisplayName })
            .Join(db.Users, x => x.a.TargetUserId, u => u.Id, (x, target) => new { x.a, x.ActorName, TargetName = target.DisplayName })
            .OrderByDescending(x => x.a.Id)
            .ToListAsync(ct);

        var items = rows.Take(take).Select(x => new ModerationActionResponse(
            x.a.Id, x.a.Action, x.a.ActorId, x.ActorName, x.a.TargetUserId, x.TargetName, x.a.MessageId, x.a.ChannelId, x.a.CreatedAt)).ToList();
        return Results.Ok(new ModerationLogPage(items, rows.Count > take));
    }
}
