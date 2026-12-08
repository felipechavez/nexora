import { useEffect, useState } from "react";
import { getPendingUpdate, installUpdate, isDesktop, onUpdateAvailable, type PendingUpdate } from "./index";
import { useVoice } from "../voice/VoiceContext";

/**
 * Aviso discreto de que hay una versión nueva de la aplicación de escritorio. La comprobación, la descarga y la verificación
 * de la firma las hace el lado nativo; este componente solo informa y, si se acepta, sale de la sala de voz con limpieza y
 * pide la instalación. No se muestra en el navegador.
 */
export function UpdateNotice() {
  const { leaveForUpdate } = useVoice();
  const [update, setUpdate] = useState<PendingUpdate | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [dismissed, setDismissed] = useState<string | null>(null);

  useEffect(() => {
    if (!isDesktop()) return;
    let active = true;
    // Por si el aviso salió antes de que esta página escuchara.
    getPendingUpdate().then((pending) => {
      if (active && pending) setUpdate(pending);
    }, () => undefined);
    const stop = onUpdateAvailable((next) => setUpdate(next));
    return () => {
      active = false;
      stop();
    };
  }, []);

  if (!update || dismissed === update.version) return null;
  async function install() {
    setBusy(true);
    setError(null);
    try {
      await leaveForUpdate();
      await installUpdate();
    } catch (e) {
      setError(e instanceof Error ? e.message : "No se pudo instalar la actualización.");
      setBusy(false);
    }
  }
  return (
    <div className="notice update-notice" role="status" data-testid="update-notice">
      <span>{error ?? `Hay una versión nueva de Nexora (${update.version}).`}</span>
      <button type="button" className="secondary" disabled={busy} onClick={() => void install()}>
        {busy ? "Actualizando…" : "Actualizar y reiniciar"}
      </button>
      {!busy && <button type="button" className="icon" onClick={() => setDismissed(update.version)} aria-label="Ocultar aviso">Ahora no</button>}
    </div>
  );
}
