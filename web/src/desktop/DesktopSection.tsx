import { useEffect, useState } from "react";
import { Alert } from "../components/Alert";
import { toInput, type DesktopSettingsInput } from "./index";
import { desktopSettings, useDesktopSettings } from "./settingsStore";
import { captureShortcut, shortcutLabel } from "./shortcut";

/** Ajustes de la aplicación de escritorio (atajo de push-to-talk, notificaciones, inicio con el sistema). Solo se monta en escritorio. */
export function DesktopSection() {
  const settings = useDesktopSettings();
  const [capturing, setCapturing] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    void desktopSettings.load();
  }, []);

  async function update(changes: Partial<DesktopSettingsInput>) {
    // Los ajustes se leen del almacén en el momento de guardar (no del render): un cierre obsoleto (p. ej. el del manejador
    // de teclas de la captura del atajo) no puede pisar un cambio hecho entre tanto.
    const current = desktopSettings.getSnapshot();
    if (!current) return;
    setError(null);
    try {
      await desktopSettings.save({ ...toInput(current), ...changes });
    } catch (e) {
      setError(e instanceof Error ? e.message : "No se pudieron guardar los ajustes.");
    }
  }

  useEffect(() => {
    if (!capturing) return;
    const onKey = (event: KeyboardEvent) => {
      event.preventDefault();
      event.stopPropagation();
      if (event.code === "Escape") {
        setCapturing(false);
        return;
      }
      const result = captureShortcut(event);
      if (!result) return;
      setCapturing(false);
      if ("error" in result) setError(result.error);
      else void update({ pttShortcut: result.shortcut });
    };
    window.addEventListener("keydown", onKey, true);
    return () => window.removeEventListener("keydown", onKey, true);
  });

  if (!settings) return null;
  return (
    <section aria-labelledby="desktop-title" data-testid="desktop-settings">
      <h2 id="desktop-title">Aplicación de escritorio</h2>
      <div className="field field-check">
        <label>
          <input type="checkbox" checked={settings.pttEnabled} onChange={(e) => void update({ pttEnabled: e.target.checked })} />{" "}
          Push-to-talk (el micrófono solo transmite mientras mantienes el atajo)
        </label>
        <p className="hint shortcut-row">
          <span>Atajo:</span>
          <span className="shortcut-keys">
            {shortcutLabel(settings.pttShortcut).split(" + ").map((key, i) => <kbd key={i}>{key}</kbd>)}
          </span>
          <button type="button" className="secondary small" onClick={() => { setError(null); setCapturing((c) => !c); }}>
            {capturing ? "Pulsa el atajo (Esc para cancelar)…" : "Cambiar atajo"}
          </button>
        </p>
        {settings.pttEnabled && !settings.pttActive && (
          <p className="field-error" role="alert">No se pudo registrar el atajo: puede que otra aplicación lo use. Elige otro.</p>
        )}
      </div>
      <div className="field field-check">
        <label>
          <input type="checkbox" checked={settings.notifyMentions} onChange={(e) => void update({ notifyMentions: e.target.checked })} />{" "}
          Notificar cuando me mencionan (con la ventana sin foco)
        </label>
      </div>
      <div className="field field-check">
        <label>
          <input type="checkbox" checked={settings.notifyAll} onChange={(e) => void update({ notifyAll: e.target.checked })} />{" "}
          Notificar cualquier mensaje nuevo
        </label>
        <p className="hint">Las notificaciones no incluyen el texto del mensaje.</p>
      </div>
      <div className="field field-check">
        <label>
          <input type="checkbox" checked={settings.autostart} onChange={(e) => void update({ autostart: e.target.checked })} />{" "}
          Iniciar Nexora con el sistema (arranca minimizado en la bandeja)
        </label>
      </div>
      <Alert message={error} />
    </section>
  );
}
