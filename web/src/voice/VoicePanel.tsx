import { useLocation, useNavigate } from "react-router-dom";
import { Alert } from "../components/Alert";
import type { VoiceStatus } from "./controller";
import { supportsOutputSelection } from "./devices";
import { SCREEN_UNSUPPORTED_TEXT, supportsScreenShare } from "./screen";
import { useVoice } from "./VoiceContext";

const STATUS_TEXT: Record<VoiceStatus, string> = {
  connecting: "Conectando…",
  connected: "Conectado",
  reconnecting: "Reconectando…",
  disconnected: "Desconectado",
};

/** Panel de la llamada: canal y servidor, estado de la conexión, silencio, ensordecido, salida y dispositivos. */
export function VoicePanel() {
  const { session, leave, retry, toggleMute, toggleDeafen, toggleScreenShare, openStage, startAudio, setDevice } = useVoice();
  const navigate = useNavigate();
  const { pathname } = useLocation();
  if (!session) return null;

  const active = session.status !== "disconnected";
  const outputSelectable = supportsOutputSelection();
  const canShare = supportsScreenShare();
  const streamCount = session.streams.length;

  return (
    <section className="voice-panel" aria-label="Conexión de voz">
      <p className="voice-status" role="status" data-status={session.status}>{STATUS_TEXT[session.status]}</p>
      <p className="voice-where" title={`${session.channelName} · ${session.serverName}`}>
        <span className="visually-hidden">Canal de voz </span>
        <strong>{session.channelName}</strong> · {session.serverName}
      </p>
      <Alert message={session.error} />
      {session.notice && <p className="voice-notice" role="status">{session.notice}</p>}
      {session.screenNotice && <p className="voice-notice" role="status" data-testid="screen-notice">{session.screenNotice}</p>}
      {active && !canShare && <p className="voice-notice">{SCREEN_UNSUPPORTED_TEXT}</p>}
      {session.audioBlocked && active && (
        <p className="voice-notice">
          El navegador ha bloqueado el audio hasta que interactúes con la página.{" "}
          <button type="button" className="secondary" onClick={startAudio}>Activar audio</button>
        </p>
      )}

      {active ? (
        <div className="voice-controls">
          <button
            type="button"
            className="secondary"
            aria-pressed={session.listenOnly ? undefined : session.muted || session.deafened}
            disabled={session.status === "connecting"}
            onClick={toggleMute}
          >
            {session.listenOnly ? "Activar micrófono" : "Silenciar"}
          </button>
          <button type="button" className="secondary" aria-pressed={session.deafened} disabled={session.status === "connecting"} onClick={toggleDeafen}>
            Ensordecer
          </button>
          {canShare && (
            <button
              type="button"
              className="secondary"
              aria-pressed={session.screenSharing}
              disabled={session.status !== "connected" || session.screenPending}
              onClick={toggleScreenShare}
            >
              {session.screenSharing ? "Dejar de compartir" : "Compartir pantalla"}
            </button>
          )}
          {streamCount > 0 && (
            <button
              type="button"
              className="secondary"
              onClick={() => {
                openStage();
                // Si ya estás en ese servidor, la vista se abre donde estás; si no, se va a él.
                const base = `/servers/${session.serverId}`;
                if (pathname !== base && !pathname.startsWith(`${base}/channels/`)) void navigate(base);
              }}
            >
              Ver transmisiones ({streamCount})
            </button>
          )}
          <button type="button" className="danger" onClick={leave}>Desconectar</button>
        </div>
      ) : (
        <div className="voice-controls">
          {session.canRetry && <button type="button" onClick={retry}>Volver a entrar</button>}
          <button type="button" className="secondary" onClick={leave}>Cerrar</button>
        </div>
      )}

      {active && session.status !== "connecting" && (
        <details className="voice-devices">
          <summary>Dispositivos de audio</summary>
          <div className="field">
            <label htmlFor="voice-input">Micrófono</label>
            <select id="voice-input" value={session.inputId} disabled={session.inputs.length === 0} onChange={(e) => setDevice("audioinput", e.target.value)}>
              {session.inputs.length === 0 && <option value="">Predeterminado</option>}
              {session.inputs.map((d) => <option key={d.deviceId} value={d.deviceId}>{d.label}</option>)}
            </select>
          </div>
          {outputSelectable ? (
            <div className="field">
              <label htmlFor="voice-output">Altavoz</label>
              <select id="voice-output" value={session.outputId} disabled={session.outputs.length === 0} onChange={(e) => setDevice("audiooutput", e.target.value)}>
                {session.outputs.length === 0 && <option value="">Predeterminado</option>}
                {session.outputs.map((d) => <option key={d.deviceId} value={d.deviceId}>{d.label}</option>)}
              </select>
            </div>
          ) : (
            <p className="hint">Tu navegador no permite elegir el altavoz desde la página: se usa el predeterminado del sistema.</p>
          )}
        </details>
      )}
    </section>
  );
}
