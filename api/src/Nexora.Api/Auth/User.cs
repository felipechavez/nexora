using Microsoft.AspNetCore.Identity;

namespace Nexora.Api.Auth;

public class User : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Cuenta borrada (anonimizada). La fila se conserva por las claves foráneas de mensajes, adjuntos y moderación.</summary>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>Identificador del avatar vigente; forma parte de la clave del objeto. Null si no tiene.</summary>
    public Guid? AvatarId { get; set; }
    public string? AvatarContentType { get; set; }
}

public class RefreshToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }

    /// <summary>Todos los tokens derivados de un mismo login comparten familia.</summary>
    public Guid FamilyId { get; set; }

    /// <summary>SHA-256 (hex) del token opaco; el valor en claro nunca se guarda.</summary>
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}
