using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Data;

namespace Nexora.Api.Auth;

/// <summary>
/// Invalida los access token anteriores a un cambio de contraseña, un cierre de todas las sesiones o un borrado de
/// cuenta. El token lleva la huella del SecurityStamp (claim «sst»); aquí se compara con la de la base de datos
/// (una consulta por clave primaria). Se aplica también al hub, cuyo JWT llega por la query.
/// </summary>
public static class SessionValidator
{
    public const string StampClaim = "sst";

    public static async Task ValidateAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        var presented = principal?.FindFirst(StampClaim)?.Value;
        if (!Guid.TryParse(principal?.FindFirst("sub")?.Value, out var userId) || string.IsNullOrEmpty(presented))
        {
            context.Fail("Sesión no válida.");
            return;
        }

        var db = context.HttpContext.RequestServices.GetRequiredService<NexoraDbContext>();
        var current = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.SecurityStamp, u.DeletedAt }).FirstOrDefaultAsync(context.HttpContext.RequestAborted);
        if (current is null || current.DeletedAt is not null || !StampMatches(current.SecurityStamp, presented))
            context.Fail("Sesión no válida.");
    }

    public static bool StampMatches(string? securityStamp, string? presentedHash) =>
        securityStamp is not null && presentedHash is not null && TokenService.Hash(securityStamp) == presentedHash;
}
