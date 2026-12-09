import { accountApi } from "../api/client";
import { safeHttpUrl } from "../chat/content";

/** Las URL prefirmadas caducan: con menos de este margen se vuelve a pedir antes de usarlas. */
export const RENEW_MARGIN_MS = 60_000;
/** Un fallo (404, red, URL no válida) se recuerda un momento para no repetir la petición en cada fila. */
const FAILURE_TTL_MS = 30_000;

interface Entry {
  url: string | null;
  /** Hasta cuándo vale la entrada (caducidad de la URL menos el margen, o fin del recuerdo de un fallo). */
  validUntil: number;
}

const entries = new Map<string, Entry>();
const inflight = new Map<string, Promise<string | null>>();

const keyOf = (userId: string, avatarId: string) => `${userId}:${avatarId}`;

async function fetchUrl(key: string, userId: string): Promise<string | null> {
  try {
    const { url, expiresAt } = await accountApi.avatarUrl(userId);
    const safe = safeHttpUrl(url);
    if (!safe) {
      entries.set(key, { url: null, validUntil: Date.now() + FAILURE_TTL_MS });
      return null;
    }
    const expires = Date.parse(expiresAt);
    entries.set(key, { url: safe, validUntil: (Number.isNaN(expires) ? Date.now() : expires) - RENEW_MARGIN_MS });
    return safe;
  } catch {
    entries.set(key, { url: null, validUntil: Date.now() + FAILURE_TTL_MS });
    return null;
  } finally {
    inflight.delete(key);
  }
}

/**
 * URL prefirmada https del avatar (`userId:avatarId`) o null si no hay, falla o no es http(s).
 * Las peticiones simultáneas de la misma clave comparten una sola.
 */
export function getAvatarUrl(userId: string, avatarId: string): Promise<string | null> {
  const key = keyOf(userId, avatarId);
  const cached = entries.get(key);
  if (cached && cached.validUntil > Date.now()) return Promise.resolve(cached.url);
  const pending = inflight.get(key);
  if (pending) return pending;
  const request = fetchUrl(key, userId);
  inflight.set(key, request);
  return request;
}

/** Olvida la entrada (p. ej. la imagen no cargó porque la URL caducó): la siguiente lectura pide otra. */
export function invalidateAvatar(userId: string, avatarId: string): void {
  entries.delete(keyOf(userId, avatarId));
}

/** Vacía URLs y fallos recordados: se usa al perder o cerrar la sesión y en las pruebas. */
export function clearAvatarCache(): void {
  entries.clear();
  inflight.clear();
}
