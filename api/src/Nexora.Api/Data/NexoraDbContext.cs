using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Attachments;
using Nexora.Api.Auth;
using Nexora.Api.Channels;
using Nexora.Api.Invites;
using Nexora.Api.Messages;
using Nexora.Api.Moderation;
using Nexora.Api.Servers;
using Nexora.Api.Voice;

namespace Nexora.Api.Data;

public class NexoraDbContext(DbContextOptions<NexoraDbContext> options)
    : IdentityUserContext<User, Guid>(options)
{
    public DbSet<Server> Servers => Set<Server>();
    public DbSet<Member> Members => Set<Member>();
    public DbSet<MembershipRevocation> MembershipRevocations => Set<MembershipRevocation>();
    public DbSet<VoiceCleanup> VoiceCleanups => Set<VoiceCleanup>();
    public DbSet<Channel> Channels => Set<Channel>();
    public DbSet<Invite> Invites => Set<Invite>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageMention> MessageMentions => Set<MessageMention>();
    public DbSet<ChannelReadState> ChannelReadStates => Set<ChannelReadState>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<ObjectDeletion> ObjectDeletions => Set<ObjectDeletion>();
    public DbSet<ServerBan> ServerBans => Set<ServerBan>();
    public DbSet<VoiceMute> VoiceMutes => Set<VoiceMute>();
    public DbSet<ModerationAction> ModerationActions => Set<ModerationAction>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<User>(e =>
        {
            e.Property(u => u.DisplayName).HasMaxLength(32).IsRequired();
            e.Property(u => u.AvatarContentType).HasMaxLength(16);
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

        builder.Entity<MembershipRevocation>(e =>
        {
            // Sin claves foráneas: la fila debe sobrevivir al borrado del servidor o del usuario.
            e.HasIndex(r => r.RevokedAt);
            e.HasIndex(r => r.UserId);
        });

        builder.Entity<VoiceCleanup>(e =>
        {
            // Sin claves foráneas: la fila debe sobrevivir al borrado del canal, del servidor o del usuario.
            e.HasIndex(c => c.CreatedAt);
        });

        builder.Entity<Channel>(e =>
        {
            e.Property(c => c.Name).HasMaxLength(100).IsRequired();
            e.Property(c => c.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(c => c.E2ee).HasDefaultValue(false);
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

        builder.Entity<Message>(e =>
        {
            e.Property(m => m.Content).HasMaxLength(2000).IsRequired();
            e.HasOne<Channel>().WithMany().HasForeignKey(m => m.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(m => m.Author).WithMany().HasForeignKey(m => m.AuthorId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(m => new { m.ChannelId, m.Id });
        });

        builder.Entity<MessageMention>(e =>
        {
            e.HasKey(x => new { x.MessageId, x.UserId });
            e.HasOne<Message>().WithMany(m => m.Mentions).HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ChannelReadState>(e =>
        {
            e.HasKey(x => new { x.UserId, x.ChannelId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Channel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ChannelId);
        });

        builder.Entity<Attachment>(e =>
        {
            e.Property(a => a.ObjectKey).HasMaxLength(200).IsRequired();
            e.Property(a => a.FileName).HasMaxLength(120).IsRequired();
            e.Property(a => a.ContentType).HasMaxLength(127).IsRequired();
            e.Property(a => a.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(a => a.ObjectKey).IsUnique();
            e.HasIndex(a => a.MessageId);
            e.HasIndex(a => a.ChannelId);
            e.HasIndex(a => new { a.Status, a.CreatedAt });
            e.HasOne<Channel>().WithMany().HasForeignKey(a => a.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(a => a.UploaderId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Message>().WithMany(m => m.Attachments).HasForeignKey(a => a.MessageId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ObjectDeletion>(e =>
        {
            e.HasKey(d => d.ObjectKey);
            e.Property(d => d.ObjectKey).HasMaxLength(200);
            e.HasIndex(d => d.CreatedAt);
        });

        builder.Entity<ServerBan>(e =>
        {
            e.HasKey(b => new { b.ServerId, b.UserId });
            e.HasOne<Server>().WithMany().HasForeignKey(b => b.ServerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(b => b.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(b => b.BannedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<VoiceMute>(e =>
        {
            e.HasKey(m => new { m.ServerId, m.UserId });
            e.HasOne<Server>().WithMany().HasForeignKey(m => m.ServerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(m => m.MutedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ModerationAction>(e =>
        {
            e.Property(a => a.Action).HasConversion<string>().HasMaxLength(24);
            e.HasOne<Server>().WithMany().HasForeignKey(a => a.ServerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(a => a.ActorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(a => a.TargetUserId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(a => new { a.ServerId, a.Id }); // el Id es un UUID v7: el orden por Id es el cronológico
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
