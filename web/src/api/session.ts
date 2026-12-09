import { ApiError, networkError, toApiError } from "./errors";
import type { AuthResponse, User } from "./types";

/**
 * Estado de sesión en memoria. El access token nunca se guarda en localStorage ni sessionStorage;
 * el refresh lo lleva la cookie HttpOnly que gestiona la API.
 */
let accessToken: string | null = null;
let inflightRefresh: Promise<AuthResponse> | null = null;
const lostListeners = new Set<() => void>();

export const REFRESH_LOCK = "nexora-refresh";
export const REFRESH_TIMEOUT_MS = 10_000;

/** El servidor rechazó el token en vigor (p. ej. cambió el stamp): el siguiente token de tiempo real se renueva sí o sí. */
let tokenStale = false;

export function markAccessTokenStale(): void {
  tokenStale = true;
}

export function getAccessToken(): string | null {
  return accessToken;
}

export function setAccessToken(token: string | null): void {
  accessToken = token;
}

/** Avisa de que la sesión ya no es recuperable (refresh fallido o cierre). Devuelve la función para darse de baja. */
export function onSessionLost(listener: () => void): () => void {
  lostListeners.add(listener);
  return () => lostListeners.delete(listener);
}

export function notifySessionLost(): void {
  accessToken = null;
  for (const listener of [...lostListeners]) listener();
}

async function postRefresh(): Promise<AuthResponse> {
  // Tope de tiempo: un fetch colgado retendría el lock de refresh de todas las pestañas.
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), REFRESH_TIMEOUT_MS);
  try {
    const response = await fetch("/api/auth/refresh", { method: "POST", credentials: "include", signal: controller.signal });
    if (!response.ok) throw await toApiError(response);
    const auth = (await response.json()) as AuthResponse;
    accessToken = auth.accessToken;
    return auth;
  } catch (error) {
    // Un fallo de red o un timeout no es un 401: no cierra la sesión.
    throw error instanceof ApiError ? error : networkError();
  } finally {
    clearTimeout(timer);
  }
}

/**
 * Renueva la sesión con la cookie de refresh.
 *
 * La API trata dos refresh simultáneos con la misma cookie como reutilización y revoca la sesión,
 * así que nunca debe haber dos en vuelo:
 *  - dentro de la pestaña, todas las llamadas comparten una única promesa (single-flight);
 *  - entre pestañas, se serializan con Web Locks. Si otra pestaña acaba de refrescar, este refresh
 *    usa la cookie ya rotada, que es válida. Sin Web Locks solo se aplica el single-flight.
 */
export function refreshSession(): Promise<AuthResponse> {
  if (inflightRefresh) return inflightRefresh;

  const run = (): Promise<AuthResponse> =>
    typeof navigator !== "undefined" && navigator.locks?.request
      ? navigator.locks.request(REFRESH_LOCK, postRefresh)
      : postRefresh();

  const promise = run().finally(() => {
    if (inflightRefresh === promise) inflightRefresh = null;
  });
  inflightRefresh = promise;
  return promise;
}

/** Margen antes de la caducidad en el que el token ya se considera vencido. */
export const TOKEN_EXPIRY_MARGIN_MS = 30_000;

/** Caducidad (ms desde epoch) leída del claim `exp` del JWT, o null si el token no es un JWT legible. */
export function tokenExpiry(token: string): number | null {
  try {
    const payload = token.split(".")[1];
    if (!payload) return null;
    const json = atob(payload.replace(/-/g, "+").replace(/_/g, "/"));
    const exp = (JSON.parse(json) as { exp?: unknown }).exp;
    return typeof exp === "number" ? exp * 1000 : null;
  } catch {
    return null;
  }
}

/**
 * Token para el tiempo real (`accessTokenFactory` de SignalR). Si falta o está a punto de caducar, renueva con
 * `refreshSession`, es decir, con el mismo single-flight y el mismo lock entre pestañas que el resto de la app:
 * nunca lanza un refresh propio. Si el refresh es rechazado con 401, la sesión se da por perdida.
 */
export async function getRealtimeToken(): Promise<string> {
  const current = accessToken;
  const expiry = current ? tokenExpiry(current) : null;
  if (current && !tokenStale && (expiry === null || expiry - Date.now() > TOKEN_EXPIRY_MARGIN_MS)) return current;
  try {
    const token = (await refreshSession()).accessToken;
    tokenStale = false;
    return token;
  } catch (error) {
    // Un fallo de red o 5xx deja el token marcado como obsoleto: el siguiente intento vuelve a refrescar.
    if (error instanceof ApiError && error.status === 401) notifySessionLost();
    throw error;
  }
}

/** Intenta restaurar la sesión al cargar la app. Devuelve null si no hay sesión válida. */
export async function restoreSession(): Promise<User | null> {
  try {
    return (await refreshSession()).user;
  } catch (error) {
    if (!(error instanceof ApiError)) console.warn("No se pudo restaurar la sesión.");
    return null;
  }
}

/** Solo para pruebas: reinicia el estado del módulo. */
export function resetSessionForTests(): void {
  accessToken = null;
  tokenStale = false;
  inflightRefresh = null;
  lostListeners.clear();
}
