import type { Member } from "../api/types";

export const MAX_CONTENT_LENGTH = 2000;

export interface MentionPick {
  userId: string;
  displayName: string;
}

function escapeRegExp(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

/** Convierte el texto del editor (`@Nombre`) al formato del servidor (`<@id>`) para las menciones elegidas. */
export function toWire(text: string, picks: readonly MentionPick[]): string {
  let result = text;
  // Los nombres más largos primero: «Ana María» antes que «Ana».
  for (const pick of [...picks].sort((a, b) => b.displayName.length - a.displayName.length)) {
    // Sin lookbehind (Safari anterior a 16.4): el carácter previo se captura y se devuelve.
    const pattern = new RegExp(`(^|[^\\p{L}\\p{N}_])@${escapeRegExp(pick.displayName)}(?![\\p{L}\\p{N}_])`, "gu");
    result = result.replace(pattern, (_whole, before: string) => `${before}<@${pick.userId}>`);
  }
  return result;
}

/** Inverso de `toWire` para editar: `<@id>` pasa a `@Nombre` si el miembro es conocido; si no, se deja tal cual. */
export function fromWire(content: string, members: readonly Member[]): { text: string; picks: MentionPick[] } {
  const picks = new Map<string, MentionPick>();
  const text = content.replace(/<@([0-9a-fA-F-]{36})>/g, (whole, id: string) => {
    const member = members.find((m) => m.userId.toLowerCase() === id.toLowerCase());
    if (!member) return whole;
    picks.set(member.userId, { userId: member.userId, displayName: member.displayName });
    return `@${member.displayName}`;
  });
  return { text, picks: [...picks.values()] };
}

/** Consulta de autocompletado: el `@texto` pegado al cursor, si lo hay. */
export function mentionQuery(text: string, caret: number): { start: number; query: string } | null {
  const before = text.slice(0, caret);
  const match = /(?:^|\s)@([^\s@]{0,32})$/.exec(before);
  if (!match) return null;
  return { start: caret - match[1]!.length - 1, query: match[1]! };
}

export function filterMembers(members: readonly Member[], query: string, limit = 6): Member[] {
  const needle = query.toLowerCase();
  return members.filter((m) => m.displayName.toLowerCase().includes(needle)).slice(0, limit);
}
