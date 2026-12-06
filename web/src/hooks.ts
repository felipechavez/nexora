import { useCallback, useEffect, useRef, useState } from "react";
import { ApiError } from "./api/errors";

export interface Loaded<T> {
  data: T | null;
  error: Error | null;
  loading: boolean;
  reload: () => void;
  setData: (data: T | ((previous: T | null) => T | null)) => void;
}

/** Carga datos asíncronos al montar o cuando cambia `key`. Descarta respuestas obsoletas. */
export function useLoad<T>(load: () => Promise<T>, key: string): Loaded<T> {
  const [state, setState] = useState<{ data: T | null; error: Error | null; loading: boolean; key: string }>({
    data: null, error: null, loading: true, key,
  });
  const [version, setVersion] = useState(0);
  const loadRef = useRef(load);
  useEffect(() => {
    loadRef.current = load;
  });

  useEffect(() => {
    let active = true;
    loadRef.current().then(
      (data) => active && setState({ data, error: null, loading: false, key }),
      (error: unknown) =>
        active && setState({ data: null, error: error instanceof Error ? error : new Error(String(error)), loading: false, key }),
    );
    return () => {
      active = false;
    };
  }, [key, version]);

  const reload = useCallback(() => setVersion((v) => v + 1), []);
  const setData = useCallback((next: T | ((previous: T | null) => T | null)) => {
    setState((s) => ({
      ...s,
      data: typeof next === "function" ? (next as (previous: T | null) => T | null)(s.data) : next,
    }));
  }, []);

  // Mientras cambia la clave se muestra «cargando» en vez de datos de otro recurso.
  const stale = state.key !== key;
  return {
    data: stale ? null : state.data,
    error: stale ? null : state.error,
    loading: stale || state.loading,
    reload,
    setData,
  };
}

export const RATE_LIMIT_TEXT = "Estás haciendo demasiadas acciones seguidas. Espera unos segundos e inténtalo de nuevo.";

export function errorText(error: unknown): string {
  // 429: crear, editar o borrar mensajes y pedir subidas tienen límite propio.
  if (error instanceof ApiError && error.status === 429) return RATE_LIMIT_TEXT;
  return error instanceof Error ? error.message : "Ha ocurrido un error inesperado.";
}
