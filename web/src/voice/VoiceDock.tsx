import { createContext, useContext, useMemo, useState, type ReactNode } from "react";

/**
 * Destino de la tarjeta de voz. `ServerView` registra la ranura del pie de su barra lateral y `VoicePanel`
 * se pinta en ella con un portal; sin destino (Inicio, Ajustes) se queda en `.app-main`.
 * Remontar la interfaz del panel es inocuo: la conexión vive en `VoiceContext`.
 */
interface VoiceDockValue {
  target: HTMLElement | null;
  setTarget: (element: HTMLElement | null) => void;
}

const VoiceDockContext = createContext<VoiceDockValue>({ target: null, setTarget: () => {} });

export function VoiceDockProvider({ children }: { children: ReactNode }) {
  const [target, setTarget] = useState<HTMLElement | null>(null);
  const value = useMemo(() => ({ target, setTarget }), [target]);
  return <VoiceDockContext value={value}>{children}</VoiceDockContext>;
}

/** Elemento donde se pinta la tarjeta de voz, o `null` si no hay ranura montada. */
// eslint-disable-next-line react-refresh/only-export-components
export function useVoiceDockTarget(): HTMLElement | null {
  return useContext(VoiceDockContext).target;
}

/** `ref` de la ranura: registra el elemento al montarla y lo olvida al desmontarla. */
// eslint-disable-next-line react-refresh/only-export-components
export function useVoiceDockSlot(): (element: HTMLElement | null) => void {
  return useContext(VoiceDockContext).setTarget;
}
