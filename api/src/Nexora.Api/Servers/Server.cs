using Nexora.Api.Auth;

namespace Nexora.Api.Servers;

public enum ServerRole
{
    Member = 0,
    Admin = 1,
    Owner = 2,
}

public class Server
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Outbox de revocaciones: se inserta en la MISMA transacción que borra una membresía (expulsión, abandono o servidor
/// borrado). El reconciliador de grupos la usa para sacar a las conexiones aunque falle Redis en el momento.
/// </summary>
public class MembershipRevocation
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid ServerId { get; set; }
    public DateTimeOffset RevokedAt { get; set; }
}

public class Member
{
    public Guid ServerId { get; set; }
    public Guid UserId { get; set; }
    public ServerRole Role { get; set; }
    public DateTimeOffset JoinedAt { get; set; }
    public User User { get; set; } = null!;
}
