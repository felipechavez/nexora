/**
 * Puente con la app de escritorio (Tauri v2). La ventana de escritorio carga esta misma web y Tauri inyecta
 * `window.__TAURI__` (opción `withGlobalTauri`, también para contenido remoto). Sin dependencias: solo se tipa lo mínimo.
 * En el navegador no existe y todo el módulo es un no-op.
 */

export interface TauriEvent<T> {
  payload: T;
}

export interface TauriGlobal {
  core: { invoke: <T>(command: string, args?: Record<string, unknown>) => Promise<T> };
  event: { listen: <T>(event: string, handler: (event: TauriEvent<T>) => void) => Promise<() => void> };
}

declare global {
  interface Window {
    __TAURI__?: TauriGlobal;
  }
}

export function getTauri(): TauriGlobal | null {
  if (typeof window === "undefined") return null;
  const tauri = window.__TAURI__;
  return tauri && typeof tauri.core?.invoke === "function" && typeof tauri.event?.listen === "function" ? tauri : null;
}

/** Llama a un comando propio. Los errores de Rust llegan como texto (ya en español): se convierten en `Error`. */
export async function invoke<T>(command: string, args?: Record<string, unknown>): Promise<T> {
  const tauri = getTauri();
  if (!tauri) throw new Error("La aplicación de escritorio no está disponible.");
  try {
    return await tauri.core.invoke<T>(command, args);
  } catch (error) {
    throw new Error(typeof error === "string" && error ? error : "No se pudo completar la acción en la aplicación de escritorio.", { cause: error });
  }
}

/** Escucha un evento del lado nativo. Devuelve la función que deja de escucharlo (sirve aunque se llame antes de que `listen` responda). */
export function listen<T>(event: string, handler: (payload: T) => void): () => void {
  const tauri = getTauri();
  if (!tauri) return () => undefined;
  let stopped = false;
  let unlisten: (() => void) | null = null;
  tauri.event.listen<T>(event, (e) => handler(e.payload)).then(
    (fn) => {
      if (stopped) fn();
      else unlisten = fn;
    },
    () => undefined,
  );
  return () => {
    stopped = true;
    unlisten?.();
    unlisten = null;
  };
}
