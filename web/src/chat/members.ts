import type { Member } from "../api/types";

/** En línea primero; dentro de cada grupo, por nombre. */
export function sortMembers(members: readonly Member[]): Member[] {
  return [...members].sort(
    (a, b) => Number(!!b.online) - Number(!!a.online) || a.displayName.localeCompare(b.displayName, "es"),
  );
}
