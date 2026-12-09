import {
  DefaultHttpClient, HttpClient, HubConnectionBuilder, LogLevel, NullLogger, type HttpRequest, type HttpResponse, type HubConnection, type IRetryPolicy,
} from "@microsoft/signalr";
import { getRealtimeToken, markAccessTokenStale, notifySessionLost } from "../api/session";

export const HUB_URL = "/hubs/chat";

/**
 * SignalR pierde el código HTTP: ante un 401 de la negociación lanza `FailedToNegotiateWithServerError` con solo el texto.
 * Este cliente HTTP envuelve al de la librería y recuerda el estado de la última respuesta de la conexión; `consumeUnauthorized`
 * lo lee y lo limpia (cada fallo se consulta una sola vez, así un 401 viejo no se confunde con un fallo posterior sin petición).
 * Cada petición empieza reiniciando el indicador, y hay un cliente por conexión.
 */
export class UnauthorizedTracker extends HttpClient {
  private readonly inner = new DefaultHttpClient(NullLogger.instance);
  private lastStatus: number | null = null;

  override async send(request: HttpRequest): Promise<HttpResponse> {
    this.lastStatus = null;
    const response = await this.inner.send(request);
    this.lastStatus = response.statusCode;
    return response;
  }

  override getCookieString(url: string): string {
    return this.inner.getCookieString(url);
  }

  /** ¿La última petición de esta conexión respondió 401? Limpia el indicador. */
  consumeUnauthorized(): boolean {
    const unauthorized = this.lastStatus === 401;
    this.lastStatus = null;
    return unauthorized;
  }
}

const trackers = new WeakMap<HubConnection, UnauthorizedTracker>();

/** Alternativa por si algún error conserva `statusCode` (p. ej. un `HttpError` sin envolver). */
function hasUnauthorizedStatus(error: unknown): boolean {
  return typeof error === "object" && error !== null && (error as { statusCode?: unknown }).statusCode === 401;
}

/** ¿El fallo de esta conexión fue un 401 de la API? Consume el indicador de la conexión. */
export function isUnauthorized(error: unknown, connection?: HubConnection): boolean {
  const tracked = (connection ? trackers.get(connection)?.consumeUnauthorized() : false) ?? false;
  return tracked || hasUnauthorizedStatus(error);
}

/**
 * Política de reconexión automática. Reintenta siempre (1 s, 2 s, 4 s… hasta 30 s, con algo de azar), salvo con un 401:
 * el token en memoria ya no vale (p. ej. el stamp cambió), así que se marca como obsoleto para que `getRealtimeToken`
 * refresque antes de la siguiente negociación. Si tras ese refresh vuelve a dar 401, la sesión se da por perdida y se
 * devuelve null para detener la reconexión. `onConnected` reinicia el contador al recuperar la conexión.
 */
export function createRetryPolicy(consumeUnauthorized: () => boolean = () => false): IRetryPolicy & { onConnected: () => void } {
  let refreshedFor401 = false;
  return {
    onConnected: () => { refreshedFor401 = false; },
    nextRetryDelayInMilliseconds: ({ previousRetryCount, retryReason }) => {
      // Se consulta siempre (sin cortocircuito) para limpiar el indicador del intento fallido.
      const byTracker = consumeUnauthorized();
      if (byTracker || hasUnauthorizedStatus(retryReason)) {
        if (refreshedFor401) {
          notifySessionLost();
          return null;
        }
        refreshedFor401 = true;
        markAccessTokenStale();
        return 0;
      }
      return Math.min(30_000, 1000 * 2 ** previousRetryCount) + Math.floor(Math.random() * 500);
    },
  };
}

/**
 * Conexión SignalR. El token sale de `getRealtimeToken`: si caducó, renueva con el refresh compartido
 * (single-flight y lock entre pestañas) y nunca con uno propio. SignalR lo envía como `access_token`.
 */
export function createHubConnection(url: string = HUB_URL): HubConnection {
  const tracker = new UnauthorizedTracker();
  const policy = createRetryPolicy(() => tracker.consumeUnauthorized());
  const connection = new HubConnectionBuilder()
    .withUrl(url, { accessTokenFactory: getRealtimeToken, httpClient: tracker })
    .withAutomaticReconnect(policy)
    .configureLogging(LogLevel.Warning)
    .build();
  trackers.set(connection, tracker);
  connection.onreconnected(policy.onConnected);
  return connection;
}
