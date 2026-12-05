import type { Role } from "../api/types";

export const ROLE_LABEL: Record<Role, string> = { Owner: "Propietario", Admin: "Administrador", Member: "Miembro" };

export function inviteLink(code: string): string {
  return `${window.location.origin}/invite/${encodeURIComponent(code)}`;
}
