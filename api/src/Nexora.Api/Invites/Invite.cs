namespace Nexora.Api.Invites;

public class Invite
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public Guid ServerId { get; set; }
    public Guid CreatedById { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public int? MaxUses { get; set; }
    public int Uses { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
