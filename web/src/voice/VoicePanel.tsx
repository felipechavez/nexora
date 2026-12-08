import { createPortal } from "react-dom";
import { useLocation, useNavigate } from "react-router-dom";
import { Alert } from "../components/Alert";
import { HangUpIcon, HeadphonesIcon, MicIcon, ScreenIcon } from "../components/icons";
import type { VoiceStatus } from "./controller";
import { supportsOutputSelection } from "./devices";
import { SCREEN_UNSUPPORTED_TEXT, supportsScreenShare } from "./screen";
import { useAuth } from "../auth/AuthContext";
import { useDesktopSettings } from "../desktop/settingsStore";
import { shortcutLabel } from "../desktop/shortcut";
import { SERVER_MUTED_TEXT } from "./messages";
import { decryptFailureText } from "./e2ee";
import { LockIcon } from "./icons";
import { participantsOf } from "./state";
import { useVoice } from "./VoiceContext";
import { useVoiceDockTarget } from "./VoiceDock";

const STATUS_TEXT: Record<VoiceStatus, string> = {
  connecting: "Conectando…",
  connected: "Conectado",
  reconnecting: "Reconectando…",
  disconnected: "Desconectado",
};

/**
 * Tarjeta de la llamada: canal y servidor, estado de la conexión, silencio, ensordecido, pantalla, salida y dispositivos.
 * Con una ranura de barra lateral registrada (ver VoiceDock) se pinta ahí mediante un portal; si no, en `.app-main`.
 */
export function VoicePanel() {
  const { session, states, leave, retry, changePassword, toggleMute, toggleDeafen, toggleScreenShare, openStage, startAudio, setDevice } = useVoice();
  const { user } = useAuth();
  const desktop = useDesktopSettings();
  const navigate = useNavigate();
  const { pathname } = useLocation();
  const dock = useVoiceDockTarget();
  if (!session) return null;

  const active = session.status !== "disconnected";
  // El aviso de LiveKit manda; el estado de voz del servidor lo confirma para quien aún no lo ha recibido.
  const serverMuted = participantsOf(states, session.channelId).some((p) => p.userId === user?.id && p.serverMuted);
  const micBlocked = session.micBlocked || serverMuted;
  const outputSelectable = supportsOutputSelection();
  const canShare = supportsScreenShare();
  const streamCount = session.streams.length;
  const muteLabel = session.listenOnly ? "Activar micrófono" : "Silenciar";
  const shareLabel = session.screenSharing ? "Dejar de compartir" : "Compartir pantalla";
  const nameOf = (userId: string) => participantsOf(states, session.channelId).find((p) => p.userId === userId)?.displayName ?? "otro participante";
  const namesWith = (status: string, others = false) =>
    Object.entries(session.encryption).filter(([id, st]) => st === status && (!others || id !== user?.id)).map(([id]) => nameOf(id));
  const undecryptable = active ? namesWith("failed") : [];
  // La propia conexión nunca queda en «plain» (no se publica sin cifrar), pero se excluye por si acaso.
  const unencrypted = active ? namesWith("plain", true) : [];

  const panel = (
    <section className={`voice-panel${active ? "" : " is-disconnected"}`} aria-label="Conexión de voz">
      <div className="voice-head">
        <span className="voice-dot" aria-hidden="true" />
        <p className="voice-status" role="status" data-status={session.status}>{STATUS_TEXT[session.status]}</p>
        <p className="voice-where" title={`${session.channelName} · ${session.serverName}`}>
          <span className="visually-hidden">Canal de voz </span>
          <strong>{session.channelName}</strong> · {session.serverName}
          {session.e2ee && <> <LockIcon label="Cifrado de extremo a extremo" /></>}
        </p>
      </div>
      {session.e2ee && active && <p className="hint" data-testid="e2ee-status">Cifrado de extremo a extremo con la contraseña del canal.</p>}
      {undecryptable.map((name) => (
        <p key={name} className="voice-notice" role="alert" data-testid="decrypt-warning">{decryptFailureText(name)}</p>
      ))}
      {undecryptable.length > 0 && (
        <p className="voice-notice">
          <button type="button" className="dock-solid ghost" onClick={changePassword}>Reintroducir contraseña</button>
        </p>
      )}
      {unencrypted.map((name) => (
        <p key={name} className="voice-notice" role="status" data-testid="plain-warning">{name} emite sin cifrar: se ignora.</p>
      ))}
      <Alert message={session.error} />
      {micBlocked && active && <p className="voice-notice" role="status" data-testid="server-muted-notice">{SERVER_MUTED_TEXT}</p>}
      {session.notice && session.notice !== SERVER_MUTED_TEXT && <p className="voice-notice" role="status">{session.notice}</p>}
      {session.screenNotice && <p className="voice-notice" role="status" data-testid="screen-notice">{session.screenNotice}</p>}
      {active && session.pushToTalk && !micBlocked && (
        <p className="voice-ptt" role="status" data-testid="ptt-indicator" data-transmitting={session.transmitting}>
          {session.transmitting
            ? "Transmitiendo"
            : `Push-to-talk: mantén ${desktop ? shortcutLabel(desktop.pttShortcut) : "el atajo"} para hablar`}
        </p>
      )}
      {active && !canShare && <p className="voice-notice">{SCREEN_UNSUPPORTED_TEXT}</p>}
      {session.audioBlocked && active && (
        <p className="voice-notice">
          El navegador ha bloqueado el audio hasta que interactúes con la página.{" "}
          <button type="button" className="dock-solid ghost" onClick={startAudio}>Activar audio</button>
        </p>
      )}

      {active ? (
        <div className="voice-controls">
          <button
            type="button"
            className="dock-btn ghost"
            aria-label={muteLabel}
            aria-pressed={session.listenOnly ? undefined : session.muted || session.deafened}
            disabled={session.status === "connecting" || micBlocked}
            title={micBlocked ? SERVER_MUTED_TEXT : muteLabel}
            onClick={toggleMute}
          >
            <MicIcon />
            <span className="visually-hidden">{muteLabel}</span>
          </button>
          <button type="button" className="dock-btn ghost" aria-label="Ensordecer" title="Ensordecer" aria-pressed={session.deafened} disabled={session.status === "connecting"} onClick={toggleDeafen}>
            <HeadphonesIcon />
            <span className="visually-hidden">Ensordecer</span>
          </button>
          {canShare && (
            <button
              type="button"
              className="dock-btn dock-share ghost"
              aria-label={shareLabel}
              aria-pressed={session.screenSharing}
              disabled={session.status !== "connected" || session.screenPending || (!session.screenAllowed && !session.screenSharing)}
              title={!session.screenAllowed ? "Un moderador ha detenido tu pantalla: podrás volver a compartir al entrar de nuevo a la sala." : shareLabel}
              onClick={toggleScreenShare}
            >
              <ScreenIcon />
            <span className="visually-hidden">{shareLabel}</span>
            </button>
          )}
          <button type="button" className="dock-btn dock-leave ghost" aria-label="Desconectar" title="Desconectar" onClick={leave}>
            <HangUpIcon />
            <span className="visually-hidden">Desconectar</span>
          </button>
        </div>
      ) : (
        <div className="voice-actions">
          {session.canRetry && <button type="button" className="dock-solid ghost" onClick={retry}>Volver a entrar</button>}
          <button type="button" className="dock-solid ghost" onClick={leave}>Cerrar</button>
        </div>
      )}

      {active && streamCount > 0 && (
        <button
          type="button"
          className="dock-text ghost"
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
  return dock ? createPortal(panel, dock) : panel;
}
