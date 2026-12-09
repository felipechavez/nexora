import { ApiError, networkError, toApiError } from "./errors";
import { getAccessToken, notifySessionLost, refreshSession } from "./session";

interface RequestOptions {
  method?: "GET" | "POST" | "PUT" | "PATCH" | "DELETE";
  /** Objeto JSON o, para subir un archivo, un `Blob` que se envía tal cual con su propio Content-Type. */
  body?: unknown;
  /** Envía el access token y reintenta tras un 401. Por defecto true. */
  authenticated?: boolean;
  /** Incluye cookies (necesario en /api/auth para el refresh). */
  credentials?: boolean;
  /** Tiempo máximo hasta recibir la respuesta. Por defecto REQUEST_TIMEOUT_MS. */
  timeoutMs?: number;
}

/** Tope de espera de una petición a la API: pasado este tiempo se trata como un fallo de red (status 0). */
export const REQUEST_TIMEOUT_MS = 20_000;

async function send(path: string, options: RequestOptions, token: string | null): Promise<Response> {
  const headers: Record<string, string> = {};
  const raw = options.body instanceof Blob;
  if (raw) headers["Content-Type"] = (options.body as Blob).type || "application/octet-stream";
  else if (options.body !== undefined) headers["Content-Type"] = "application/json";
  if (token) headers.Authorization = `Bearer ${token}`;
  // Sin tope, un servidor que no responde dejaría colgado un «Enviando…» o un diálogo ocupado.
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), options.timeoutMs ?? REQUEST_TIMEOUT_MS);
  try {
    return await fetch(path, {
      signal: controller.signal,
      method: options.method ?? "GET",
      headers,
      body: options.body === undefined ? undefined : raw ? (options.body as Blob) : JSON.stringify(options.body),
      credentials: options.credentials ? "include" : "same-origin",
    });
  } catch {
    throw networkError();
  } finally {
    clearTimeout(timer);
  }
}

/**
 * Petición tipada a la API. Ante un 401 autenticado refresca una sola vez y reintenta;
 * si vuelve a fallar, cierra la sesión.
 */
export async function request<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const authenticated = options.authenticated ?? true;
  const usedToken = authenticated ? getAccessToken() : null;
  let response = await send(path, options, usedToken);

  if (authenticated && response.status === 401) {
    // Si otra petición ya renovó el token mientras esta volaba, basta con reintentar con el nuevo.
    if (getAccessToken() === usedToken) {
      try {
        await refreshSession();
      } catch (error) {
        // Solo un 401 del refresh invalida la sesión; un fallo de red o un 5xx se propaga sin cerrarla.
        if (!(error instanceof ApiError) || error.status !== 401) throw error;
        notifySessionLost();
        throw await toApiError(response);
      }
    }
    response = await send(path, options, getAccessToken());
    if (response.status === 401) {
      notifySessionLost();
    }
  }

  if (!response.ok) throw await toApiError(response);
  if (response.status === 204) return undefined as T;
  return (await response.json()) as T;
}
