using Nexora.Api.Attachments;
using Nexora.Api.Auth;

namespace Nexora.Api.Messages;

public class Message
{
    /// <summary>Guid v7: ordena por tiempo de creación, así que sirve de cursor.</summary>
    public Guid Id { get; set; }
    public Guid ChannelId { get; set; }
    public Guid AuthorId { get; set; }
    public string Content { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? EditedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }

    public User Author { get; set; } = null!;
    public List<MessageMention> Mentions { get; set; } = [];
    public List<Attachment> Attachments { get; set; } = [];
}

public class MessageMention
{
    public Guid MessageId { get; set; }
    public Guid UserId { get; set; }
}

/// <summary>Último mensaje leído por un usuario en un canal. Solo avanza.</summary>
public class ChannelReadState
{
    public Guid UserId { get; set; }
    public Guid ChannelId { get; set; }
    public Guid LastReadMessageId { get; set; }
}
