import type { Member } from "../api/types";

/** En línea primero; dentro de cada grupo, por nombre. */
export function sortMembers(members: readonly Member[]): Member[] {
  return [...members].sort(
    (a, b) => Number(!!b.online) - Number(!!a.online) || a.displayName.localeCompare(b.displayName, "es"),
  );
}

/** Minúsculas y sin diacríticos, para buscar «jose» y encontrar «José». */
export function normalize(text: string): string {
  return text.normalize("NFD").replace(/\p{Diacritic}/gu, "").toLowerCase();
}

/** Filtra por nombre (sin distinguir mayúsculas ni acentos) y separa en línea / desconectados, con el orden de `sortMembers`. */
export function groupMembers(members: readonly Member[], query: string): { online: Member[]; offline: Member[] } {
  const needle = normalize(query.trim());
  const matching = sortMembers(members).filter((m) => normalize(m.displayName).includes(needle));
  return { online: matching.filter((m) => m.online), offline: matching.filter((m) => !m.online) };
}
