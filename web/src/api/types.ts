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

const RANK: Record<Role, number> = { Member: 0, Admin: 1, Owner: 2 };

/** Indica si `role` alcanza el rol mínimo. Solo para ocultar la UI: la API decide. */
export function hasRole(role: Role, minimum: Role): boolean {
  return RANK[role] >= RANK[minimum];
}
