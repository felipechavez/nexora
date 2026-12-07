export type Role = "Owner" | "Admin" | "Member";
export type ChannelType = "Text" | "Voice";

export interface User {
  id: string;
  displayName: string;
  email: string;
}

export interface AuthResponse {
  accessToken: string;
  expiresIn: number;
  user: User;
}

export interface Server {
  id: string;
  name: string;
  createdAt: string;
  role: Role;
}

export interface Channel {
  id: string;
  serverId: string;
  name: string;
  type: ChannelType;
  position: number;
}

export interface Member {
  userId: string;
  displayName: string;
  role: Role;
  joinedAt: string;
  /** Presencia. Puede faltar en miembros recibidos por eventos que no la incluyen. */
  online?: boolean;
}

export interface Author {
  id: string;
  displayName: string;
}

export interface Attachment {
  id: string;
  fileName: string;
  contentType: string;
  size: number;
}

export interface Message {
  id: string;
  channelId: string;
  author: Author;
  content: string;
  createdAt: string;
  editedAt: string | null;
  deleted: boolean;
  mentions: string[];
  attachments: Attachment[];
}

export interface MessagePage {
  items: Message[];
  hasMore: boolean;
}

export interface UploadTarget {
  attachmentId: string;
  uploadUrl: string;
  headers: Record<string, string>;
  expiresAt: string;
}

export interface DownloadTarget {
  url: string;
  expiresAt: string;
}

export interface UnreadCount {
  channelId: string;
  unreadCount: number;
  mentionCount: number;
}

export interface Invite {
  id: string;
  code: string;
  serverId: string;
  createdBy: string;
  expiresAt: string | null;
  maxUses: number | null;
  uses: number;
  createdAt: string;
}

export interface VoiceParticipant {
  userId: string;
  displayName: string;
  selfMute: boolean;
  selfDeaf: boolean;
  /** Transmite pantalla en la sala (para marcarlo en el listado de canales). */
  screenSharing: boolean;
}

/** Estado de un canal de voz (GET /voice y evento VoiceStateChanged). `version` solo crece. */
export interface VoiceChannelSnapshot {
  channelId: string;
  version: number;
  participants: VoiceParticipant[];
}

export interface VoiceGrant {
  url: string;
  token: string;
  room: string;
}

const RANK: Record<Role, number> = { Member: 0, Admin: 1, Owner: 2 };

/** Indica si `role` alcanza el rol mínimo. Solo para ocultar la UI: la API decide. */
export function hasRole(role: Role, minimum: Role): boolean {
  return RANK[role] >= RANK[minimum];
}
