using Nexora.Api.Channels;
using Nexora.Api.Messages;
using Nexora.Api.Servers;

namespace Nexora.Api.Realtime;

/// <summary>
/// Contrato de eventos de SignalR (hub «/hubs/chat»). Cada evento llega con UN solo argumento, un objeto JSON
/// en camelCase con los enums como texto. Todos se difunden al grupo del servidor, es decir, a todas las
/// conexiones de sus miembros, salvo «Typing» (excluye a quien lo envía).
/// <list type="bullet">
/// <item>Ready: <see cref="ReadyEvent"/> {serverIds}. Solo a quien conecta, cuando ya está en los grupos de sus
/// servidores y registrado como online. Tras recibirlo, el cliente puede cargar historial y no leídos sin perder eventos.</item>
/// <item>MessageCreated: <see cref="MessageEvent"/> {serverId, message: MessageDto}.</item>
/// <item>MessageUpdated: <see cref="MessageEvent"/> {serverId, message: MessageDto} (mensaje editado).</item>
/// <item>MessageDeleted: <see cref="MessageDeletedEvent"/> {serverId, channelId, messageId}.</item>
/// <item>Typing: <see cref="TypingEvent"/> {serverId, channelId, user: {id, displayName}}.</item>
/// <item>PresenceChanged: <see cref="PresenceEvent"/> {userId, online}. Se envía a los grupos de los servidores del usuario.</item>
/// <item>ChannelCreated y ChannelUpdated: <see cref="ChannelEvent"/> {serverId, channel: ChannelResponse}.</item>
/// <item>ChannelDeleted: <see cref="ChannelDeletedEvent"/> {serverId, channelId}.</item>
/// <item>MemberJoined: <see cref="MemberJoinedEvent"/> {serverId, member: MemberResponse}.</item>
/// <item>MemberLeft: <see cref="MemberLeftEvent"/> {serverId, userId}. Va al resto del grupo. Quien es expulsado
/// recibe además el suyo directamente (es lo último que le llega de ese servidor); quien abandona, no.</item>
/// <item>MemberRoleChanged: <see cref="MemberRoleChangedEvent"/> {serverId, userId, role}.</item>
/// <item>ServerDeleted: <see cref="ServerDeletedEvent"/> {serverId}. Se envía a las conexiones de todos los miembros y después salen del grupo.</item>
/// </list>
/// Métodos del cliente (invocables): <c>Typing(serverId, channelId)</c>.
/// </summary>
public static class ChatEvents
{
    public const string Ready = "Ready";
    public const string MessageCreated = "MessageCreated";
    public const string MessageUpdated = "MessageUpdated";
    public const string MessageDeleted = "MessageDeleted";
    public const string Typing = "Typing";
    public const string PresenceChanged = "PresenceChanged";
    public const string ChannelCreated = "ChannelCreated";
    public const string ChannelUpdated = "ChannelUpdated";
    public const string ChannelDeleted = "ChannelDeleted";
    public const string MemberJoined = "MemberJoined";
    public const string MemberLeft = "MemberLeft";
    public const string MemberRoleChanged = "MemberRoleChanged";
    public const string ServerDeleted = "ServerDeleted";
}

public sealed record ReadyEvent(IReadOnlyList<Guid> ServerIds);
public sealed record UserRef(Guid Id, string DisplayName);
public sealed record MessageEvent(Guid ServerId, MessageDto Message);
public sealed record MessageDeletedEvent(Guid ServerId, Guid ChannelId, Guid MessageId);
public sealed record TypingEvent(Guid ServerId, Guid ChannelId, UserRef User);
public sealed record PresenceEvent(Guid UserId, bool Online);
public sealed record ChannelEvent(Guid ServerId, ChannelResponse Channel);
public sealed record ChannelDeletedEvent(Guid ServerId, Guid ChannelId);
public sealed record MemberJoinedEvent(Guid ServerId, MemberResponse Member);
public sealed record MemberLeftEvent(Guid ServerId, Guid UserId);
public sealed record MemberRoleChangedEvent(Guid ServerId, Guid UserId, ServerRole Role);
public sealed record ServerDeletedEvent(Guid ServerId);
