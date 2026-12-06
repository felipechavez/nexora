export const TYPING_THROTTLE_MS = 3000;
export const TYPING_TTL_MS = 8000;

/** userId -> nombre y momento en que deja de mostrarse. */
export type TypingMap = Record<string, { name: string; expiresAt: number }>;

export function addTyping(map: TypingMap, user: { id: string; displayName: string }, now: number): TypingMap {
  return { ...map, [user.id]: { name: user.displayName, expiresAt: now + TYPING_TTL_MS } };
}

export function removeTyping(map: TypingMap, userId: string): TypingMap {
  if (!(userId in map)) return map;
  const rest = { ...map };
  delete rest[userId];
  return rest;
}

/** Quita a quien lleva ~8 s sin eventos. Devuelve el mismo objeto si no cambia nada. */
export function pruneTyping(map: TypingMap, now: number): TypingMap {
  const alive = Object.entries(map).filter(([, v]) => v.expiresAt > now);
  return alive.length === Object.keys(map).length ? map : Object.fromEntries(alive);
}

export function typingLabel(map: TypingMap): string | null {
  const names = Object.values(map).map((v) => v.name);
  if (names.length === 0) return null;
  return names.length === 1 ? `${names[0]} está escribiendo…` : "Varios están escribiendo…";
}

/** Limita el aviso «escribiendo» a uno cada `interval` ms como máximo. */
export function createTypingThrottle(send: () => void, now: () => number = Date.now, interval = TYPING_THROTTLE_MS) {
  let last = -Infinity;
  return {
    ping(): void {
      const t = now();
      if (t - last < interval) return;
      last = t;
      send();
    },
  };
}
