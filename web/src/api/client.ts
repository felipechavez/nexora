import { ApiError } from "./errors";
import { request } from "./http";
import { setAccessToken } from "./session";
import type { AuthResponse, Channel, ChannelType, Invite, Member, Role, Server } from "./types";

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

export const serversApi = {
  list: () => request<Server[]>("/api/servers"),
  create: (name: string) => request<Server>("/api/servers", { method: "POST", body: { name } }),
  rename: (serverId: string, name: string) =>
    request<Server>(`/api/servers/${serverId}`, { method: "PATCH", body: { name } }),
  remove: (serverId: string) => request<void>(`/api/servers/${serverId}`, { method: "DELETE" }),
};

export const channelsApi = {
  list: (serverId: string) => request<Channel[]>(`/api/servers/${serverId}/channels`),
  create: (serverId: string, name: string, type: ChannelType) =>
    request<Channel>(`/api/servers/${serverId}/channels`, { method: "POST", body: { name, type } }),
  rename: (serverId: string, channelId: string, name: string) =>
    request<Channel>(`/api/servers/${serverId}/channels/${channelId}`, { method: "PATCH", body: { name } }),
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

export const invitesApi = {
  list: (serverId: string) => request<Invite[]>(`/api/servers/${serverId}/invites`),
  create: (serverId: string, expiresAt: string | null, maxUses: number | null) =>
    request<Invite>(`/api/servers/${serverId}/invites`, { method: "POST", body: { expiresAt, maxUses } }),
  revoke: (serverId: string, inviteId: string) =>
    request<void>(`/api/servers/${serverId}/invites/${inviteId}`, { method: "DELETE" }),
  accept: (code: string) =>
    request<Server>(`/api/invites/${encodeURIComponent(code)}/accept`, { method: "POST" }),
};
