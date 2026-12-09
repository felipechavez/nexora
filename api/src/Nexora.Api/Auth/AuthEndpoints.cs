using System.Data;
using System.Net.Mail;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Realtime;
using Nexora.Api.Invites;
using Nexora.Api.Servers;

namespace Nexora.Api.Auth;

public sealed record RegisterRequest(string? Email, string? DisplayName, string? Password, string? InviteCode);
public sealed record LoginRequest(string? Email, string? Password);
public sealed record UserResponse(Guid Id, string DisplayName, string Email, Guid? AvatarId);
public sealed record AuthResponse(string AccessToken, int ExpiresIn, UserResponse User);

public static class AuthEndpoints
{
    public const string CookieName = "nexora_refresh";
    public const string CookiePath = "/api/auth";

    // Clave del advisory lock que serializa los registros (arranque de la comunidad).
    private const long RegistrationLockKey = 7_001_001;

    // Hash ficticio para igualar el coste de login con un correo inexistente.
    private static readonly string DummyHash = new PasswordHasher<User>().HashPassword(new User(), Guid.NewGuid().ToString("N"));

    public static void Map(IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth").AllowAnonymous().RequireRateLimiting("auth");
        auth.MapPost("/register", Register);
        auth.MapPost("/login", Login);
        auth.MapPost("/refresh", Refresh);
        auth.MapPost("/logout", Logout);

        app.MapGet("/api/me", Me).RequireAuthorization();
    }

    private static IResult InvalidCredentials() =>
        ApiResults.Unauthorized("Credenciales no válidas", "Correo o contraseña incorrectos.");

    private static async Task<IResult> Register(
        RegisterRequest request, NexoraDbContext db, UserManager<User> users, TokenService tokens,
        TimeProvider time, HttpContext http, IOptions<AuthOptions> authOptions, RealtimeNotifier notifier, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        var email = request.Email?.Trim() ?? string.Empty;
        if (email.Length is 0 or > 256 || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email)
            errors.Add("email", "El correo no es válido.");
        var displayName = errors.Name("displayName", request.DisplayName, 32);
        if (string.IsNullOrEmpty(request.Password) || request.Password.Length > 128)
            errors.Add("password", "La contraseña es obligatoria y debe tener como máximo 128 caracteres.");
        if (request.InviteCode is { Length: > 64 })
            errors.Add("inviteCode", "El código de invitación no es válido.");
        if (errors.Any) return errors.ToResult();

        var now = time.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        // Serializa los registros: evita que dos peticiones simultáneas pasen por la excepción de arranque.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RegistrationLockKey})", ct);
        var firstUser = !await db.Users.AnyAsync(ct);

        Guid? serverId = null;
        if (!string.IsNullOrWhiteSpace(request.InviteCode))
        {
            serverId = await InviteEndpoints.ConsumeAsync(db, request.InviteCode, now, ct);
        }
        if (serverId is null && !firstUser)
            return ApiResults.Forbidden("El registro está cerrado: se necesita una invitación válida.");

        var user = new User { Id = Guid.NewGuid(), UserName = email, Email = email, DisplayName = displayName, CreatedAt = now };
        var created = await users.CreateAsync(user, request.Password!);
        if (!created.Succeeded)
        {
            // La transacción se revierte al salir: la invitación no se consume.
            if (created.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
                return ApiResults.Conflict("No se pudo completar el registro con esos datos.");
            errors.Add("password", "La contraseña no cumple los requisitos (mínimo 10 caracteres).");
            return errors.ToResult();
        }

        if (serverId is not null)
        {
            db.Members.Add(new Member { ServerId = serverId.Value, UserId = user.Id, Role = ServerRole.Member, JoinedAt = now });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        if (serverId is not null) await InviteEndpoints.AnnounceJoinAsync(db, notifier, serverId.Value, user.Id, now, ct);

        var response = await StartSessionAsync(user, tokens, http, authOptions.Value, ct);
        return Results.Created("/api/me", response);
    }

    private static async Task<IResult> Login(
        LoginRequest request, UserManager<User> users, TokenService tokens, HttpContext http,
        IOptions<AuthOptions> authOptions, ILogger<TokenService> logger, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 256)
            errors.Add("email", "El correo es obligatorio.");
        if (string.IsNullOrEmpty(request.Password) || request.Password.Length > 128)
            errors.Add("password", "La contraseña es obligatoria.");
        if (errors.Any) return errors.ToResult();

        var user = await users.FindByEmailAsync(request.Email!.Trim());
        if (user is null)
        {
            users.PasswordHasher.VerifyHashedPassword(new User(), DummyHash, request.Password!);
            return InvalidCredentials();
        }

        // Bloqueado y contraseña errónea dan la misma respuesta: no se revela el estado de la cuenta.
        if (await users.IsLockedOutAsync(user)) return InvalidCredentials();
        if (!await users.CheckPasswordAsync(user, request.Password!))
        {
            await users.AccessFailedAsync(user);
            logger.LogInformation("Login fallido del usuario {UserId}.", user.Id);
            return InvalidCredentials();
        }

        await users.ResetAccessFailedCountAsync(user);
        return Results.Ok(await StartSessionAsync(user, tokens, http, authOptions.Value, ct));
    }

    private static async Task<IResult> Refresh(
        TokenService tokens, HttpContext http, IOptions<AuthOptions> authOptions, CancellationToken ct)
    {
        var presented = http.Request.Cookies[CookieName];
        var rotation = string.IsNullOrEmpty(presented) ? null : await tokens.RotateAsync(presented, ct);
        if (rotation is null)
        {
            DeleteRefreshCookie(http, authOptions.Value);
            return ApiResults.Unauthorized("Sesión no válida", "La sesión ha caducado o no es válida.");
        }

        SetRefreshCookie(http, rotation.Refresh, authOptions.Value);
        return Results.Ok(BuildResponse(rotation.User, tokens));
    }

    private static async Task<IResult> Logout(
        TokenService tokens, HttpContext http, IOptions<AuthOptions> authOptions, CancellationToken ct)
    {
        var presented = http.Request.Cookies[CookieName];
        if (!string.IsNullOrEmpty(presented)) await tokens.RevokeByTokenAsync(presented, ct);
        DeleteRefreshCookie(http, authOptions.Value);
        return Results.NoContent();
    }

    private static async Task<IResult> Me(System.Security.Claims.ClaimsPrincipal principal, NexoraDbContext db, CancellationToken ct)
    {
        var id = principal.GetUserId();
        var me = await db.Users.AsNoTracking().Where(u => u.Id == id)
            .Select(u => new UserResponse(u.Id, u.DisplayName, u.Email!, u.AvatarId)).FirstOrDefaultAsync(ct);
        return me is null ? ApiResults.Unauthorized("Sesión no válida", "El usuario ya no existe.") : Results.Ok(me);
    }

    internal static async Task<AuthResponse> StartSessionAsync(
        User user, TokenService tokens, HttpContext http, AuthOptions options, CancellationToken ct)
    {
        var refresh = await tokens.IssueRefreshTokenAsync(user.Id, Guid.NewGuid(), ct);
        SetRefreshCookie(http, refresh, options);
        return BuildResponse(user, tokens);
    }

    internal static AuthResponse BuildResponse(User user, TokenService tokens)
    {
        var (token, expiresIn) = tokens.CreateAccessToken(user);
        return new AuthResponse(token, expiresIn, ToResponse(user));
    }

    internal static UserResponse ToResponse(User user) =>
        new(user.Id, user.DisplayName, user.Email!, user.AvatarId);

    private static CookieOptions CookieOptionsFor(AuthOptions options) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = options.CookieSecure,
        Path = CookiePath,
    };

    private static void SetRefreshCookie(HttpContext http, IssuedRefreshToken refresh, AuthOptions options)
    {
        var cookie = CookieOptionsFor(options);
        cookie.Expires = refresh.ExpiresAt;
        http.Response.Cookies.Append(CookieName, refresh.Value, cookie);
    }

    internal static void DeleteRefreshCookie(HttpContext http, AuthOptions options) =>
        http.Response.Cookies.Delete(CookieName, CookieOptionsFor(options));
}
