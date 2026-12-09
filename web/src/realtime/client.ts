import type { HubConnection } from "@microsoft/signalr";
import { ApiError } from "../api/errors";
import { notifySessionLost, refreshSession } from "../api/session";
import { createHubConnection, isUnauthorized } from "./hub";
import { HUB_EVENT_NAMES, type ClientEvents } from "./events";

export type ConnectionStatus = "connecting" | "connected" | "reconnecting";
export interface ConnectionState {
  status: ConnectionStatus;
  /** True entre el `Ready` de la API y la siguiente caída: ya se puede cargar historial y no leídos. */
  ready: boolean;
}

type Handler<K extends keyof ClientEvents> = (payload: ClientEvents[K]) => void;

const RETRY_START_MS = 1000;
const RETRY_MAX_MS = 15_000;
/** Una conexión que aguanta este tiempo se considera sana: el backoff vuelve a empezar. */
export const STABLE_AFTER_MS = 10_000;

/** Resultado del refresh forzado por un 401: renovada, sesión perdida (401 del refresh) o fallo transitorio (red o 5xx). */
export type UnauthorizedOutcome = "refreshed" | "lost" | "failed";

/** Renueva la sesión tras un 401 al negociar. Si el refresh es rechazado con 401 la sesión se da por perdida. */
async function refreshAfterUnauthorized(): Promise<UnauthorizedOutcome> {
  try {
    await refreshSession();
    return "refreshed";
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) {
      notifySessionLost();
      return "lost";
    }
    return "failed";
  }
}

/** Una conexión SignalR con bus de eventos y estado. La crea y destruye el proveedor de tiempo real. */
export class RealtimeClient {
  private connection: HubConnection | null = null;
  private stopped = false;
  private everReady = false;
  private state: ConnectionState = { status: "connecting", ready: false };
  private closes = 0;
  private readySince: number | null = null;
  /** Ya se refrescó la sesión por un 401 sin que la conexión llegara a abrirse: un segundo 401 seguido cierra la sesión. */
  private refreshedFor401 = false;
  private retryTimer: ReturnType<typeof setTimeout> | null = null;
  private readonly handlers = new Map<string, Set<(payload: never) => void>>();
  private readonly stateListeners = new Set<(state: ConnectionState) => void>();

  constructor(
    private readonly factory: () => HubConnection = createHubConnection,
    private readonly onUnauthorized: () => Promise<UnauthorizedOutcome> = refreshAfterUnauthorized,
  ) {}

  getState(): ConnectionState {
    return this.state;
  }

  onState(listener: (state: ConnectionState) => void): () => void {
    this.stateListeners.add(listener);
    return () => this.stateListeners.delete(listener);
  }

  on<K extends keyof ClientEvents>(name: K, handler: Handler<K>): () => void {
    const set = this.handlers.get(name) ?? new Set();
    set.add(handler as (payload: never) => void);
    this.handlers.set(name, set);
    return () => set.delete(handler as (payload: never) => void);
  }

  start(): void {
    this.stopped = false;
    const connection = this.factory();
    this.connection = connection;

    for (const name of HUB_EVENT_NAMES) connection.on(name, (payload: never) => this.emit(name, payload));
    connection.on("Ready", (payload: { serverIds?: string[] }) => {
      const reconnected = this.everReady;
      this.everReady = true;
      this.readySince = Date.now();
      this.setState({ status: "connected", ready: true });
      this.emit("Ready", { serverIds: payload?.serverIds ?? [], reconnected });
    });
    connection.onreconnecting(() => this.setState({ status: "reconnecting", ready: false }));
    // Tras reconectar la API vuelve a enviar Ready, que es lo que dispara la recarga de datos.
    connection.onreconnected(() => this.setState({ status: "connected", ready: this.state.ready }));
    connection.onclose(() => {
      if (this.stopped) return;
      this.setState({ status: "reconnecting", ready: false });
      // Backoff también en el primer intento tras el cierre: si el servidor acepta y cierra al instante no hay bucle.
      // Solo se reinicia si la conexión anterior llegó a estar lista y aguantó un tiempo.
      if (this.readySince !== null && Date.now() - this.readySince >= STABLE_AFTER_MS) this.closes = 0;
      this.readySince = null;
      const wait = Math.min(RETRY_MAX_MS, RETRY_START_MS * 2 ** this.closes);
      this.closes += 1;
      void this.connect(connection, wait);
    });

    void this.connect(connection, 0);
  }

  /** Detiene la conexión (cierre de sesión o desmontaje). */
  stop(): void {
    this.stopped = true;
    if (this.retryTimer) clearTimeout(this.retryTimer);
    this.retryTimer = null;
    const connection = this.connection;
    this.connection = null;
    connection?.stop().catch(() => undefined);
  }

  /** Avisa de que el usuario escribe. Los fallos se ignoran: es solo un indicador. */
  typing(serverId: string, channelId: string): void {
    const connection = this.connection;
    if (!connection || !this.state.ready) return;
    connection.invoke("Typing", serverId, channelId).catch(() => undefined);
  }

  /** La conexión inicial no se reintenta sola en SignalR: se repite aquí con espera creciente. */
  private async connect(connection: HubConnection, firstWait: number): Promise<void> {
    let wait = firstWait;
    while (!this.stopped && this.connection === connection) {
      if (wait > 0) {
        await new Promise<void>((resolve) => {
          this.retryTimer = setTimeout(resolve, wait);
        });
        if (this.stopped || this.connection !== connection) return;
      }
      try {
        await connection.start();
        this.refreshedFor401 = false;
        return;
      } catch (error) {
        if (this.stopped) return;
        this.setState({ status: "reconnecting", ready: false });
        if (isUnauthorized(error, connection)) {
          // El token puede seguir vigente por su `exp` pero no por el stamp: se fuerza un refresh. Si ya se refrescó y
          // la conexión no llegó a abrirse, un segundo 401 seguido significa sesión perdida.
          if (this.refreshedFor401) {
            notifySessionLost();
            return;
          }
          const outcome = await this.onUnauthorized();
          if (outcome === "lost" || this.stopped) return;
          if (outcome === "refreshed") {
            this.refreshedFor401 = true;
            wait = 0;
            continue;
          }
          // Fallo de red o 5xx: no cuenta como «ya refrescado»; sigue el backoff y el siguiente 401 vuelve a intentarlo.
        }
        wait = wait === 0 ? RETRY_START_MS : Math.min(wait * 2, RETRY_MAX_MS);
      }
    }
  }

  private emit<K extends keyof ClientEvents>(name: K, payload: ClientEvents[K]): void {
    for (const handler of [...(this.handlers.get(name) ?? [])]) {
      try {
        (handler as Handler<K>)(payload);
      } catch {
        // Un manejador defectuoso no debe cortar el resto. No se registra el contenido del evento.
        console.error(`Error al procesar el evento ${name}.`);
      }
    }
  }

  private setState(next: ConnectionState): void {
    if (next.status === this.state.status && next.ready === this.state.ready) return;
    this.state = next;
    for (const listener of [...this.stateListeners]) listener(next);
  }
}
