using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Auth;
using Nexora.Api.Channels;
using Nexora.Api.Invites;
using Nexora.Api.Servers;

namespace Nexora.Api.Data;

public class NexoraDbContext(DbContextOptions<NexoraDbContext> options)
    : IdentityUserContext<User, Guid>(options)
{
    public DbSet<Server> Servers => Set<Server>();
    public DbSet<Member> Members => Set<Member>();
    public DbSet<Channel> Channels => Set<Channel>();
    public DbSet<Invite> Invites => Set<Invite>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<User>(e =>
        {
            e.Property(u => u.DisplayName).HasMaxLength(32).IsRequired();
        });

        builder.Entity<Server>(e =>
        {
            e.Property(s => s.Name).HasMaxLength(100).IsRequired();
        });

        builder.Entity<Member>(e =>
        {
            e.HasKey(m => new { m.ServerId, m.UserId });
            e.Property(m => m.Role).HasConversion<string>().HasMaxLength(16);
            e.HasOne<Server>().WithMany().HasForeignKey(m => m.ServerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(m => m.User).WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(m => m.UserId);
            // Un único Owner por servidor.
            e.HasIndex(m => m.ServerId).IsUnique().HasFilter("\"Role\" = 'Owner'");
        });

        builder.Entity<Channel>(e =>
        {
            e.Property(c => c.Name).HasMaxLength(100).IsRequired();
            e.Property(c => c.Type).HasConversion<string>().HasMaxLength(16);
            e.HasOne<Server>().WithMany().HasForeignKey(c => c.ServerId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(c => new { c.ServerId, c.Position });
        });

        builder.Entity<Invite>(e =>
        {
            e.Property(i => i.Code).HasMaxLength(64).IsRequired();
            e.HasIndex(i => i.Code).IsUnique();
            e.HasOne<Server>().WithMany().HasForeignKey(i => i.ServerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(i => i.CreatedById).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(i => i.ServerId);
        });

        builder.Entity<RefreshToken>(e =>
        {
            e.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasIndex(t => t.FamilyId);
            e.HasOne<User>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
