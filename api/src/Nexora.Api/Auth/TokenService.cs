using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Nexora.Api.Common;
using Nexora.Api.Data;

namespace Nexora.Api.Auth;

public sealed record IssuedRefreshToken(string Value, DateTimeOffset ExpiresAt);

public sealed record RotationResult(User User, IssuedRefreshToken Refresh);

public sealed class TokenService(
    IOptions<JwtOptions> jwtOptions,
    IOptions<AuthOptions> authOptions,
    NexoraDbContext db,
    TimeProvider time,
    ILogger<TokenService> logger)
{
    /// <summary>Crea el JWT de acceso (vida corta) y devuelve también su duración en segundos.</summary>
    public (string Token, int ExpiresInSeconds) CreateAccessToken(User user)
    {
        var jwt = jwtOptions.Value;
        var now = time.GetUtcNow();
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            ]),
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            NotBefore = now.UtcDateTime,
            Expires = now.AddMinutes(jwt.AccessTokenMinutes).UtcDateTime,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)), SecurityAlgorithms.HmacSha256),
        };
        return (new JsonWebTokenHandler().CreateToken(descriptor), jwt.AccessTokenMinutes * 60);
    }

    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// <summary>Emite un refresh token nuevo en la familia indicada. Guarda solo su hash.</summary>
    public async Task<IssuedRefreshToken> IssueRefreshTokenAsync(Guid userId, Guid familyId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var value = Base64Url(RandomNumberGenerator.GetBytes(32));
        var expires = now.AddDays(authOptions.Value.RefreshTokenDays);
        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            FamilyId = familyId,
            TokenHash = Hash(value),
            CreatedAt = now,
            ExpiresAt = expires,
        });
        await db.SaveChangesAsync(ct);
        return new IssuedRefreshToken(value, expires);
    }

    /// <summary>
    /// Rota un refresh token. El «claim» es un UPDATE condicional atómico: solo una petición concurrente
    /// puede gastar el token. Si se presenta uno ya usado, se revoca toda la familia.
    /// Devuelve null si el token no es válido.
    /// </summary>
    public async Task<RotationResult?> RotateAsync(string presented, CancellationToken ct)
    {
        var hash = Hash(presented);
        var now = time.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var claimed = await db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, (DateTimeOffset?)now), ct);

        var current = await db.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (current is null) return null;

        if (claimed == 0)
        {
            if (current.UsedAt is not null)
            {
                logger.LogWarning("Reutilización de refresh token detectada; se revoca la familia {FamilyId} del usuario {UserId}.",
                    current.FamilyId, current.UserId);
                await RevokeFamilyAsync(current.FamilyId, ct);
                await tx.CommitAsync(ct);
            }
            return null;
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == current.UserId, ct);
        if (user is null) return null;

        var refresh = await IssueRefreshTokenAsync(user.Id, current.FamilyId, ct);
        await tx.CommitAsync(ct);
        return new RotationResult(user, refresh);
    }

    /// <summary>Revoca la familia del token presentado (logout). Idempotente.</summary>
    public async Task RevokeByTokenAsync(string presented, CancellationToken ct)
    {
        var hash = Hash(presented);
        var familyId = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.TokenHash == hash).Select(t => (Guid?)t.FamilyId).FirstOrDefaultAsync(ct);
        if (familyId is not null) await RevokeFamilyAsync(familyId.Value, ct);
    }

    private Task<int> RevokeFamilyAsync(Guid familyId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, (DateTimeOffset?)now), ct);
    }

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
