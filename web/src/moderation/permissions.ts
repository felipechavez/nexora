import { hasRole, type Role } from "../api/types";

/** Quién modera: Admin u Owner. Solo para ocultar la UI: la API decide. */
export function isModerator(role: Role): boolean {
  return hasRole(role, "Admin");
}

/**
 * Jerarquía de la moderación (igual que la de expulsar): un Admin solo modera a un Member, el Owner a todos, y nadie
 * al Owner ni a sí mismo. `actorId` puede faltar mientras carga la sesión: entonces no se ofrece nada.
 */
export function canModerate(actor: { id: string | undefined; role: Role }, target: { id: string; role: Role }): boolean {
  if (!actor.id || actor.id === target.id) return false;
  if (target.role === "Owner") return false;
  if (actor.role === "Owner") return true;
  return actor.role === "Admin" && target.role === "Member";
}
