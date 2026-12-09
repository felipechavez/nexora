using System.Net.Mail;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Attachments;
using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;
using Nexora.Api.Voice;

namespace Nexora.Api.Account;

public sealed record UpdateProfileRequest(string? DisplayName);
public sealed record ChangeEmailRequest(string? Email, string? CurrentPassword);
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
public sealed record DeleteAccountRequest(string? Password, string? Confirmation);
public sealed record OwnedServer(Guid Id, string Name);

/// <summary>
/// Cuenta del usuario: perfil, correo, contraseña, cierre de todas las sesiones y borrado. Contraseña, cierre de sesiones
/// y borrado van bajo /api/auth porque la cookie de refresh solo viaja a esa ruta. Todos usan la política «account».
/// Una contraseña actual errónea da siempre 400 (nunca 401: el cliente lo tomaría por sesión caducada).
/// </summary>
public static class AccountEndpoints
{
    public const string DeletedDisplayName = "Usuario eliminado";
    public const string DeleteConfirmation = "ELIMINAR";

    public static void Map(IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/api/me").RequireAuthorization().RequireRateLimiting("account");
        me.MapPatch("", UpdateProfile);
        me.MapPut("/email", ChangeEmail);

        var auth = app.MapGroup("/api/auth").RequireAuthorization().RequireRateLimiting("account");
        auth.MapPost("/password", ChangePassword);
        auth.MapPost("/logout-all", LogoutAll);
        auth.MapPost("/delete-account", DeleteAccount);
    }

    private static IResult WrongPassword(string field)
    {
        var errors = new ValidationErrors();
        errors.Add(field, "La contraseña no es correcta.");
        return errors.ToResult();
    }

    private static async Task<IResult> UpdateProfile(
        UpdateProfileRequest request, ClaimsPrincipal principal, UserManager<User> users, RealtimeNotifier notifier)
    {
        var errors = new ValidationErrors();
        var displayName = errors.Name("displayName", request.DisplayName, 32);
        if (errors.Any) return errors.ToResult();

        var user = await users.FindByIdAsync(principal.GetUserId().ToString());
        if (user is null) return ApiResults.Unauthorized("Sesión no válida", "El usuario ya no existe.");

        user.DisplayName = displayName;
        var updated = await users.UpdateAsync(user);
        if (!updated.Succeeded) return ApiResults.BadRequest("No se pudo guardar el perfil.");

        await notifier.PublishUserUpdatedAsync(user.Id);
        return Results.Ok(AuthEndpoints.ToResponse(user));
    }

    private static async Task<IResult> ChangeEmail(
        ChangeEmailRequest request, ClaimsPrincipal principal, UserManager<User> users)
    {
        // El correo se valida ANTES de tocar el contador de fallos: un correo inválido no cuenta contra la contraseña.
        var errors = new ValidationErrors();
        var email = request.Email?.Trim() ?? string.Empty;
        if (email.Length is 0 or > 256 || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email)
            errors.Add("email", "El correo no es válido.");
        if (string.IsNullOrEmpty(request.CurrentPassword) || request.CurrentPassword.Length > 128)
            errors.Add("currentPassword", "La contraseña actual es obligatoria.");
        if (errors.Any) return errors.ToResult();

        var user = await users.FindByIdAsync(principal.GetUserId().ToString());
        if (user is null) return ApiResults.Unauthorized("Sesión no válida", "El usuario ya no existe.");
        if (!await CurrentPassword.VerifyAsync(users, user, request.CurrentPassword!)) return WrongPassword("currentPassword");

        const string duplicate = "No se pudo completar el cambio de correo con esos datos.";
        var other = await users.FindByEmailAsync(email);
        if (other is not null && other.Id != user.Id) return ApiResults.Conflict(duplicate);

        user.Email = email;
        user.UserName = email;
        var updated = await users.UpdateAsync(user);
        if (!updated.Succeeded)
        {
            if (updated.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName")) return ApiResults.Conflict(duplicate);
            return ApiResults.BadRequest("No se pudo guardar el correo.");
        }
        return Results.Ok(AuthEndpoints.ToResponse(user));
    }

    private static async Task<IResult> ChangePassword(
        ChangePasswordRequest request, ClaimsPrincipal principal, UserManager<User> users, TokenService tokens,
        RealtimeNotifier notifier, HttpContext http, IOptions<AuthOptions> authOptions, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        if (string.IsNullOrEmpty(request.CurrentPassword) || request.CurrentPassword.Length > 128)
            errors.Add("currentPassword", "La contraseña actual es obligatoria.");
        if (string.IsNullOrEmpty(request.NewPassword) || request.NewPassword.Length > 128)
            errors.Add("newPassword", "La contraseña nueva es obligatoria y debe tener como máximo 128 caracteres.");
        if (errors.Any) return errors.ToResult();

        var userId = principal.GetUserId();
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null) return ApiResults.Unauthorized("Sesión no válida", "El usuario ya no existe.");

        // Primero la verificación que cuenta fallos; ChangePasswordAsync (que rota el SecurityStamp) solo después.
        if (!await CurrentPassword.VerifyAsync(users, user, request.CurrentPassword!)) return WrongPassword("currentPassword");
        var changed = await users.ChangePasswordAsync(user, request.CurrentPassword!, request.NewPassword!);
        if (!changed.Succeeded)
        {
            errors.Add("newPassword", "La contraseña no cumple los requisitos (mínimo 10 caracteres).");
            return errors.ToResult();
        }

        var presented = http.Request.Cookies[AuthEndpoints.CookieName];
        var family = string.IsNullOrEmpty(presented) ? null : await tokens.FindActiveFamilyAsync(presented, userId, ct);
        await tokens.RevokeAllAsync(userId, family, ct);

        // Con la familia actual identificada se conserva su cookie; si no, se crea una sesión nueva con cookie nueva.
        var response = family is null
            ? await AuthEndpoints.StartSessionAsync(user, tokens, http, authOptions.Value, ct)
            : AuthEndpoints.BuildResponse(user, tokens);
        await notifier.DisconnectUserAsync(userId);
        return Results.Ok(response);
    }

    private static async Task<IResult> LogoutAll(
        ClaimsPrincipal principal, UserManager<User> users, TokenService tokens, RealtimeNotifier notifier,
        HttpContext http, IOptions<AuthOptions> authOptions, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null) return ApiResults.Unauthorized("Sesión no válida", "El usuario ya no existe.");

        await users.UpdateSecurityStampAsync(user);
        await tokens.RevokeAllAsync(userId, null, ct);
        AuthEndpoints.DeleteRefreshCookie(http, authOptions.Value);
        await notifier.DisconnectUserAsync(userId);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAccount(
        DeleteAccountRequest request, ClaimsPrincipal principal, NexoraDbContext db, UserManager<User> users, TokenService tokens,
        RealtimeNotifier notifier, VoiceCleanupService voice, TimeProvider time, HttpContext http,
        IOptions<AuthOptions> authOptions, ILoggerFactory loggers, CancellationToken ct)
    {
        var logger = loggers.CreateLogger("Nexora.Api.Account.AccountEndpoints");
        var errors = new ValidationErrors();
        if (string.IsNullOrEmpty(request.Password) || request.Password.Length > 128)
            errors.Add("password", "La contraseña es obligatoria.");
        // La confirmación se comprueba antes de la contraseña: un error aquí no cuenta como fallo de contraseña.
        if (!string.Equals(request.Confirmation, DeleteConfirmation, StringComparison.Ordinal))
            errors.Add("confirmation", $"Escribe {DeleteConfirmation} para confirmar.");
        if (errors.Any) return errors.ToResult();

        var userId = principal.GetUserId();
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null) return ApiResults.Unauthorized("Sesión no válida", "El usuario ya no existe.");
        if (!await CurrentPassword.VerifyAsync(users, user, request.Password!)) return WrongPassword("password");

        var now = time.GetUtcNow();
        List<Guid> serverIds;
        List<VoiceCleanup> cleanups = [];
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // Serializa con cualquier INSERT con clave foránea al usuario (unirse, enviar un mensaje...).
            await db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"AspNetUsers\" WHERE \"Id\" = {userId} FOR UPDATE", ct);
            await db.Entry(user).ReloadAsync(ct);
            if (user.DeletedAt is not null) return ApiResults.Unauthorized("Sesión no válida", "El usuario ya no existe.");

            var owned = await db.Members.AsNoTracking().Where(m => m.UserId == userId && m.Role == ServerRole.Owner)
                .Join(db.Servers, m => m.ServerId, s => s.Id, (m, s) => new { s.Id, s.Name }).ToListAsync(ct);
            if (owned.Count > 0)
                return ApiResults.Conflict(
                    "Eres propietario de uno o más servidores: bórralos antes de eliminar la cuenta.",
                    new Dictionary<string, object?> { ["servers"] = owned.Select(s => new OwnedServer(s.Id, s.Name)).ToList() });

            // Antes de borrar las membresías: después ya no se pueden consultar y los compañeros no recibirían el aviso.
            serverIds = await db.Members.AsNoTracking().Where(m => m.UserId == userId).Select(m => m.ServerId).ToListAsync(ct);
            foreach (var serverId in serverIds)
            {
                db.MembershipRevocations.Add(MemberEndpoints.Revocation(userId, serverId, time));
                var cleanup = VoiceCleanup.RemoveUser(serverId, userId, null, time);
                db.VoiceCleanups.Add(cleanup);
                cleanups.Add(cleanup);
            }
            await db.SaveChangesAsync(ct);

            await db.Members.Where(m => m.UserId == userId).ExecuteDeleteAsync(ct);
            await db.ChannelReadStates.Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);
            await db.VoiceMutes.Where(v => v.UserId == userId).ExecuteDeleteAsync(ct);
            await db.Invites.Where(i => i.CreatedById == userId).ExecuteDeleteAsync(ct);
            await tokens.DeleteAllAsync(userId, ct);

            // El avatar vigente se encola ANTES de poner AvatarId a null (la fila ya está bloqueada y recargada).
            if (user.AvatarId is { } avatarId)
                await ObjectDeletionQueue.EnqueueAsync(db, [AvatarImages.Key(userId, avatarId)], now, ct);

            user.Email = null;
            user.NormalizedEmail = null;
            user.UserName = null;
            user.NormalizedUserName = null;
            user.PasswordHash = null;
            user.PhoneNumber = null;
            user.DisplayName = DeletedDisplayName;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.ConcurrencyStamp = Guid.NewGuid().ToString("N");
            user.LockoutEnabled = true;
            user.LockoutEnd = DateTimeOffset.MaxValue;
            user.AvatarId = null;
            user.AvatarContentType = null;
            user.DeletedAt = now;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        await notifier.PublishUserUpdatedAsync(userId, serverIds);
        foreach (var serverId in serverIds) await notifier.MemberLeftAsync(serverId, userId, notifyUser: false);
        await voice.TryNowAsync(cleanups);
        await notifier.DisconnectUserAsync(userId);
        await RemoveLateMembershipsAsync(db, notifier, voice, time, userId, logger, ct);

        AuthEndpoints.DeleteRefreshCookie(http, authOptions.Value);
        logger.LogInformation("Cuenta {UserId} eliminada.", userId);
        return Results.NoContent();
    }

    /// <summary>
    /// Red de seguridad tras el commit: si una petición concurrente dejó una membresía, se borra (y se anuncia). Un Owner no se
    /// toca: solo se avisa (IDs), porque indicaría un servidor sin propietario que hay que revisar a mano.
    /// </summary>
    private static async Task RemoveLateMembershipsAsync(
        NexoraDbContext db, RealtimeNotifier notifier, VoiceCleanupService voice, TimeProvider time, Guid userId,
        ILogger logger, CancellationToken ct)
    {
        try
        {
            var late = await db.Members.AsNoTracking().Where(m => m.UserId == userId)
                .Select(m => new { m.ServerId, m.Role }).ToListAsync(ct);
            if (late.Count == 0) return;

            foreach (var owner in late.Where(m => m.Role == ServerRole.Owner))
                logger.LogWarning("Tras borrar la cuenta {UserId} sigue siendo propietario del servidor {ServerId}.", userId, owner.ServerId);

            var removable = late.Where(m => m.Role != ServerRole.Owner).Select(m => m.ServerId).ToList();
            if (removable.Count == 0) return;

            var cleanups = new List<VoiceCleanup>();
            foreach (var serverId in removable)
            {
                db.MembershipRevocations.Add(MemberEndpoints.Revocation(userId, serverId, time));
                var cleanup = VoiceCleanup.RemoveUser(serverId, userId, null, time);
                db.VoiceCleanups.Add(cleanup);
                cleanups.Add(cleanup);
            }
            await db.SaveChangesAsync(ct);
            await db.Members.Where(m => m.UserId == userId && m.Role != ServerRole.Owner).ExecuteDeleteAsync(ct);
            foreach (var serverId in removable) await notifier.MemberLeftAsync(serverId, userId, notifyUser: false);
            await voice.TryNowAsync(cleanups);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "No se pudieron revisar las membresías restantes de la cuenta borrada {UserId}.", userId);
        }
    }
}
