import { ApiError } from "./errors";
import { request } from "./http";
import { setAccessToken } from "./session";
import type {
  AuthResponse, AvatarUrl, Ban, Channel, ChannelType, DownloadTarget, Invite, Member, Message, MessagePage, ModerationPage, Role, Server, UnreadCount, UploadTarget, User, VoiceChannelSnapshot, VoiceGrant,
} from "./types";

function startSession(auth: AuthResponse): AuthResponse {
  setAccessToken(auth.accessToken);
  return auth;
}

export const authApi = {
  async login(email: string, password: string): Promise<AuthResponse> {
    return startSession(
      await request<AuthResponse>("/api/auth/login", {
        method: "POST", body: { email, password }, authenticated: false, credentials: true,
      }),
    );
  },
  async register(email: string, displayName: string, password: string, inviteCode?: string): Promise<AuthResponse> {
    return startSession(
      await request<AuthResponse>("/api/auth/register", {
        method: "POST",
        body: { email, displayName, password, inviteCode: inviteCode || null },
        authenticated: false,
        credentials: true,
      }),
    );
  },
  async logout(): Promise<void> {
    try {
      await request<void>("/api/auth/logout", { method: "POST", authenticated: false, credentials: true });
    } catch (error) {
      // Un 401 significa que la sesión ya no es válida: el cierre queda confirmado.
      // Un fallo de red o un 5xx se propaga: la cookie de refresh puede seguir viva.
      if (!(error instanceof ApiError) || error.status !== 401) throw error;
    }
    setAccessToken(null);
  },
};

export const accountApi = {
  /** Nombre visible. Responde con el usuario completo. */
  updateProfile: (displayName: string) => request<User>("/api/me", { method: "PATCH", body: { displayName } }),
  changeEmail: (email: string, currentPassword: string) =>
    request<User>("/api/me/email", { method: "PUT", body: { email, currentPassword } }),
  /** Cambia la contraseña: las demás sesiones caen y esta recibe un access token nuevo (el anterior ya no vale). */
  async changePassword(currentPassword: string, newPassword: string): Promise<AuthResponse> {
    return startSession(
      await request<AuthResponse>("/api/auth/password", {
        method: "POST", body: { currentPassword, newPassword }, credentials: true,
      }),
    );
  },
  /** La imagen viaja sin envolver, con su Content-Type (PNG, JPEG o WebP). */
  uploadAvatar: (image: Blob) => request<User>("/api/me/avatar", { method: "PUT", body: image }),
  removeAvatar: () => request<User>("/api/me/avatar", { method: "DELETE" }),
  /** URL prefirmada del avatar de un usuario (uno mismo o un compañero); 404 si no hay o no se puede ver. */
  avatarUrl: (userId: string) => request<AvatarUrl>(`/api/users/${userId}/avatar`),
  /** Cierra todas las sesiones, la actual incluida. */
  async logoutAll(): Promise<void> {
    await request<void>("/api/auth/logout-all", { method: "POST", credentials: true });
    setAccessToken(null);
  },
  async deleteAccount(password: string, confirmation: string): Promise<void> {
    await request<void>("/api/auth/delete-account", { method: "POST", body: { password, confirmation }, credentials: true });
    setAccessToken(null);
  },
};

export const serversApi = {
  list: () => request<Server[]>("/api/servers"),
  create: (name: string) => request<Server>("/api/servers", { method: "POST", body: { name } }),
  rename: (serverId: string, name: string) =>
    request<Server>(`/api/servers/${serverId}`, { method: "PATCH", body: { name } }),
  remove: (serverId: string) => request<void>(`/api/servers/${serverId}`, { method: "DELETE" }),
};

export const channelsApi = {
  list: (serverId: string) => request<Channel[]>(`/api/servers/${serverId}/channels`),
  create: (serverId: string, name: string, type: ChannelType, e2ee?: boolean) =>
    request<Channel>(`/api/servers/${serverId}/channels`, { method: "POST", body: e2ee === undefined ? { name, type } : { name, type, e2ee } }),
  /** `e2ee` solo se envía en canales de voz; cambiarlo desconecta a quienes estén dentro. */
  rename: (serverId: string, channelId: string, name: string, e2ee?: boolean) =>
    request<Channel>(`/api/servers/${serverId}/channels/${channelId}`, { method: "PATCH", body: e2ee === undefined ? { name } : { name, e2ee } }),
  remove: (serverId: string, channelId: string) =>
    request<void>(`/api/servers/${serverId}/channels/${channelId}`, { method: "DELETE" }),
};

export const membersApi = {
  list: (serverId: string) => request<Member[]>(`/api/servers/${serverId}/members`),
  changeRole: (serverId: string, userId: string, role: Exclude<Role, "Owner">) =>
    request<void>(`/api/servers/${serverId}/members/${userId}`, { method: "PATCH", body: { role } }),
  kick: (serverId: string, userId: string) =>
    request<void>(`/api/servers/${serverId}/members/${userId}`, { method: "DELETE" }),
  leave: (serverId: string) => request<void>(`/api/servers/${serverId}/members/me`, { method: "DELETE" }),
};

export const bansApi = {
  list: (serverId: string) => request<Ban[]>(`/api/servers/${serverId}/bans`),
  /** Veta (y expulsa si es miembro). Idempotente. */
  ban: (serverId: string, userId: string) => request<void>(`/api/servers/${serverId}/bans/${userId}`, { method: "PUT" }),
  unban: (serverId: string, userId: string) => request<void>(`/api/servers/${serverId}/bans/${userId}`, { method: "DELETE" }),
};

export const moderationApi = {
  log: (serverId: string, before?: string, limit = 50) => {
    const query = new URLSearchParams({ limit: String(limit) });
    if (before) query.set("before", before);
    return request<ModerationPage>(`/api/servers/${serverId}/moderation-log?${query}`);
  },
  /** Silencio de servidor (persistente); quitarlo restaura el micrófono. */
  mute: (serverId: string, userId: string) => request<void>(`/api/servers/${serverId}/voice/mutes/${userId}`, { method: "PUT" }),
  unmute: (serverId: string, userId: string) => request<void>(`/api/servers/${serverId}/voice/mutes/${userId}`, { method: "DELETE" }),
  disconnect: (serverId: string, userId: string) => request<void>(`/api/servers/${serverId}/voice/${userId}/disconnect`, { method: "POST" }),
  stopScreen: (serverId: string, userId: string) => request<void>(`/api/servers/${serverId}/voice/${userId}/stop-screen`, { method: "POST" }),
};

export const invitesApi = {
  list: (serverId: string) => request<Invite[]>(`/api/servers/${serverId}/invites`),
  create: (serverId: string, expiresAt: string | null, maxUses: number | null) =>
    request<Invite>(`/api/servers/${serverId}/invites`, { method: "POST", body: { expiresAt, maxUses } }),
  revoke: (serverId: string, inviteId: string) =>
    request<void>(`/api/servers/${serverId}/invites/${inviteId}`, { method: "DELETE" }),
  accept: (code: string) =>
    request<Server>(`/api/invites/${encodeURIComponent(code)}/accept`, { method: "POST" }),
};

const channelPath = (serverId: string, channelId: string) => `/api/servers/${serverId}/channels/${channelId}`;

export const messagesApi = {
  list: (serverId: string, channelId: string, before?: string, limit = 50) => {
    const query = new URLSearchParams({ limit: String(limit) });
    if (before) query.set("before", before);
    return request<MessagePage>(`${channelPath(serverId, channelId)}/messages?${query}`);
  },
  create: (serverId: string, channelId: string, content: string, attachmentIds: string[] = []) =>
    request<Message>(`${channelPath(serverId, channelId)}/messages`, {
      method: "POST", body: attachmentIds.length > 0 ? { content, attachmentIds } : { content },
    }),
  edit: (serverId: string, channelId: string, messageId: string, content: string) =>
    request<Message>(`${channelPath(serverId, channelId)}/messages/${messageId}`, { method: "PATCH", body: { content } }),
  remove: (serverId: string, channelId: string, messageId: string) =>
    request<void>(`${channelPath(serverId, channelId)}/messages/${messageId}`, { method: "DELETE" }),
};

export const attachmentsApi = {
  prepare: (serverId: string, channelId: string, fileName: string, contentType: string, size: number) =>
    request<UploadTarget>(`${channelPath(serverId, channelId)}/attachments`, {
      method: "POST", body: { fileName, contentType, size },
    }),
  download: (serverId: string, channelId: string, attachmentId: string) =>
    request<DownloadTarget>(`${channelPath(serverId, channelId)}/attachments/${attachmentId}`),
};

export const readApi = {
  markRead: (serverId: string, channelId: string, messageId: string) =>
    request<void>(`${channelPath(serverId, channelId)}/read`, { method: "PUT", body: { messageId } }),
  unread: (serverId: string) => request<UnreadCount[]>(`/api/servers/${serverId}/unread`),
};

export const voiceApi = {
  /** Token de LiveKit de un solo uso para entrar; pedir el de otro canal saca del anterior. */
  token: (serverId: string, channelId: string) =>
    request<VoiceGrant>(`${channelPath(serverId, channelId)}/voice/token`, { method: "POST" }),
  state: (serverId: string) => request<VoiceChannelSnapshot[]>(`/api/servers/${serverId}/voice`),
  /** Señal visible para los demás; silenciar la pista de verdad es cosa del cliente. */
  setMine: (serverId: string, selfMute: boolean, selfDeaf: boolean) =>
    request<void>(`/api/servers/${serverId}/voice/me`, { method: "PUT", body: { selfMute, selfDeaf } }),
};
