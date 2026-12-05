namespace Nexora.Api.Common;

public sealed class JwtOptions
{
    public const string Section = "Jwt";

    /// <summary>Clave de firma HS256. Debe venir de configuración (mínimo 32 bytes).</summary>
    public string SigningKey { get; set; } = string.Empty;
    public string Issuer { get; set; } = "nexora";
    public string Audience { get; set; } = "nexora";
    public int AccessTokenMinutes { get; set; } = 15;
}

public sealed class AuthOptions
{
    public const string Section = "Auth";

    public int RefreshTokenDays { get; set; } = 30;

    /// <summary>Atributo Secure de la cookie de refresh. Solo se desactiva en desarrollo por HTTP.</summary>
    public bool CookieSecure { get; set; } = true;
}

public sealed class RateLimitingOptions
{
    public const string Section = "RateLimiting";

    public bool Enabled { get; set; } = true;
    public int AuthPermitLimit { get; set; } = 20;
    public int AuthWindowSeconds { get; set; } = 60;
}
