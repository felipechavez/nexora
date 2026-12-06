import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from "react";
import { RealtimeClient, type ConnectionState } from "./client";
import type { ClientEvents } from "./events";

interface RealtimeValue extends ConnectionState {
  client: RealtimeClient | null;
}

const RealtimeContext = createContext<RealtimeValue | null>(null);

/** Una sola conexión SignalR por pestaña mientras haya sesión: se monta con la carcasa autenticada y se detiene al salir. */
export function RealtimeProvider({ children, create = () => new RealtimeClient() }: { children: ReactNode; create?: () => RealtimeClient }) {
  const [value, setValue] = useState<RealtimeValue>({ client: null, status: "connecting", ready: false });
  const createRef = useRef(create);

  useEffect(() => {
    const client = createRef.current();
    const unsubscribe = client.onState((state) => setValue({ client, ...state }));
    // El arranque se difiere un tick: el montaje doble de StrictMode (desarrollo) cancela el primero antes de que
    // abra una conexión, en vez de dejar un WebSocket a medias que puede bloquear peticiones posteriores.
    const starter = setTimeout(() => client.start(), 0);
    // Se publica el cliente cuando ya está en marcha, para que los consumidores se suscriban a sus eventos.
    setValue({ client, ...client.getState() });
    return () => {
      clearTimeout(starter);
      unsubscribe();
      client.stop();
      setValue({ client: null, status: "connecting", ready: false });
    };
  }, []);

  return <RealtimeContext value={value}>{children}</RealtimeContext>;
}

// eslint-disable-next-line react-refresh/only-export-components
export function useRealtime(): RealtimeValue {
  const value = useContext(RealtimeContext);
  if (!value) throw new Error("useRealtime debe usarse dentro de RealtimeProvider.");
  return value;
}

/** Suscribe un manejador a un evento mientras el componente está montado. */
// eslint-disable-next-line react-refresh/only-export-components
export function useRealtimeEvent<K extends keyof ClientEvents>(name: K, handler: (payload: ClientEvents[K]) => void): void {
  const { client } = useRealtime();
  const handlerRef = useRef(handler);
  useEffect(() => {
    handlerRef.current = handler;
  });
  useEffect(() => client?.on(name, (payload) => handlerRef.current(payload)), [client, name]);
}
