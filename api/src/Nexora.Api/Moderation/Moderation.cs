namespace Nexora.Api.Moderation;

/// <summary>Veto de un usuario en un servidor. Mientras exista, no puede aceptar invitaciones de ese servidor.</summary>
public class ServerBan
{
    public Guid ServerId { get; set; }
    public Guid UserId { get; set; }
    public Guid BannedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Silencio de servidor en voz: mientras exista, el usuario no puede publicar micrófono en ese servidor.</summary>
public class VoiceMute
{
    public Guid ServerId { get; set; }
    public Guid UserId { get; set; }
    public Guid MutedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum ModerationActionType
{
    Kick,
    Ban,
    Unban,
    DeleteMessage,
    VoiceMute,
    VoiceUnmute,
    VoiceDisconnect,
    VoiceStopScreen,
}

/// <summary>
/// Registro de moderación. Solo IDs: nunca el contenido de un mensaje ni texto libre. No tiene clave foránea hacia
/// mensajes ni canales para sobrevivir a su borrado; se borra en cascada con el servidor.
/// </summary>
public class ModerationAction
{
    public Guid Id { get; set; }
    public Guid ServerId { get; set; }
    public Guid ActorId { get; set; }
    public ModerationActionType Action { get; set; }
    public Guid TargetUserId { get; set; }
    public Guid? MessageId { get; set; }
    public Guid? ChannelId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
