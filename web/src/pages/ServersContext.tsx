import { createContext, useContext } from "react";
import type { Server } from "../api/types";

export interface ServersValue {
  servers: Server[];
  /** Vuelve a pedir la lista a la API. */
  refresh: () => void;
  upsert: (server: Server) => void;
  remove: (serverId: string) => void;
}

export const ServersContext = createContext<ServersValue | null>(null);

export function useServers(): ServersValue {
  const value = useContext(ServersContext);
  if (!value) throw new Error("useServers debe usarse dentro de AppLayout.");
  return value;
}
