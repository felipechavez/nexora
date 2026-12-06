import { HubConnectionBuilder, LogLevel, type HubConnection, type IRetryPolicy } from "@microsoft/signalr";
import { getRealtimeToken } from "../api/session";

export const HUB_URL = "/hubs/chat";

/** Reintenta siempre (1 s, 2 s, 4 s… hasta 30 s, con algo de azar): la conexión solo termina al cerrar sesión. */
export const retryPolicy: IRetryPolicy = {
  nextRetryDelayInMilliseconds: ({ previousRetryCount }) =>
    Math.min(30_000, 1000 * 2 ** previousRetryCount) + Math.floor(Math.random() * 500),
};

/**
 * Conexión SignalR. El token sale de `getRealtimeToken`: si caducó, renueva con el refresh compartido
 * (single-flight y lock entre pestañas) y nunca con uno propio. SignalR lo envía como `access_token`.
 */
export function createHubConnection(): HubConnection {
  return new HubConnectionBuilder()
    .withUrl(HUB_URL, { accessTokenFactory: getRealtimeToken })
    .withAutomaticReconnect(retryPolicy)
    .configureLogging(LogLevel.Warning)
    .build();
}
