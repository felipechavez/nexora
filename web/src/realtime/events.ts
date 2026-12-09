import type { Channel, Member, Message, Role, VoiceChannelSnapshot } from "../api/types";

/** Eventos del hub `/hubs/chat`. Cada uno llega con un solo objeto. */
export interface HubEvents {
  MessageCreated: { serverId: string; message: Message };
  MessageUpdated: { serverId: string; message: Message };
  MessageDeleted: { serverId: string; channelId: string; messageId: string };
  Typing: { serverId: string; channelId: string; user: { id: string; displayName: string } };
  PresenceChanged: { userId: string; online: boolean };
  ChannelCreated: { serverId: string; channel: Channel };
  ChannelUpdated: { serverId: string; channel: Channel };
  ChannelDeleted: { serverId: string; channelId: string };
  MemberJoined: { serverId: string; member: Member };
  /** `banned` solo es true para el afectado cuando fue un veto. */
  MemberLeft: { serverId: string; userId: string; banned?: boolean };
  MemberRoleChanged: { serverId: string; userId: string; role: Role };
  ServerDeleted: { serverId: string };
  /** Estado completo del canal de voz, no un delta. */
  VoiceStateChanged: VoiceChannelSnapshot & { serverId: string };
  /** Cambio de nombre o de avatar de un usuario (o su borrado: «Usuario eliminado», `avatarId` null). No trae el correo. */
  UserUpdated: { userId: string; displayName: string; avatarId: string | null };
}

/** `Ready` lo emite el cliente al recibir el de la API; `reconnected` es true si ya hubo una conexión previa. */
export interface ClientEvents extends HubEvents {
  Ready: { serverIds: string[]; reconnected: boolean };
}

export const HUB_EVENT_NAMES: (keyof HubEvents)[] = [
  "MessageCreated", "MessageUpdated", "MessageDeleted", "Typing", "PresenceChanged",
  "ChannelCreated", "ChannelUpdated", "ChannelDeleted", "MemberJoined", "MemberLeft", "MemberRoleChanged", "ServerDeleted", "VoiceStateChanged", "UserUpdated",
];
