import { useState } from "react";
import { moderationApi } from "../api/client";
import type { Role, VoiceParticipant } from "../api/types";
import { Alert } from "../components/Alert";
import { Avatar } from "../components/Avatar";
import { moderationErrorText } from "../moderation/errors";
import { canModerate } from "../moderation/permissions";
import type { EncryptionStatus } from "./e2ee";
import { DeafenedIcon, LockIcon, MutedIcon, ServerMutedIcon, WarningIcon } from "./icons";

/** Contexto de moderación de la lista: quién eres y el rol de cada participante (la API decide; esto solo oculta botones). */
export interface VoiceModeration {
  serverId: string;
  actor: { id: string | undefined; role: Role };
  roleOf: (userId: string) => Role | undefined;
}

type VoiceAction = "mute" | "unmute" | "disconnect" | "stop-screen";

function runAction(serverId: string, userId: string, action: VoiceAction): Promise<void> {
  switch (action) {
    case "mute": return moderationApi.mute(serverId, userId);
    case "unmute": return moderationApi.unmute(serverId, userId);
    case "disconnect": return moderationApi.disconnect(serverId, userId);
    case "stop-screen": return moderationApi.stopScreen(serverId, userId);
  }
}

/** Estado en texto de un participante (solo apoyo visual: los iconos con texto alternativo siguen siendo la fuente accesible). */
function stateText(p: VoiceParticipant, talking: boolean): string {
  if (p.selfDeaf) return "ensordecido";
  if (p.selfMute || p.serverMuted) return "silenciado";
  if (p.screenSharing) return "en directo";
  return talking ? "hablando" : "conectado";
}

/** Ecualizador de 4 barras: solo CSS (@keyframes eq) y decorativo, sin role="img". */
function SpeakingBars() {
  return (
    <span className="speaking-bars" aria-hidden="true">
      <span /><span /><span /><span />
    </span>
  );
}

/** Quién está en un canal de voz, con silencio, ensordecido e indicador de quién habla. */
export function VoiceParticipants({ channelName, participants, speaking, currentUserId, onWatch, moderation, encryption, profileOf }: {
  channelName: string;
  participants: readonly VoiceParticipant[];
  speaking: ReadonlySet<string>;
  currentUserId: string | undefined;
  /** «Ver» en la marca de transmisión de otro participante. */
  onWatch?: (userId: string) => void;
  /** Si se indica, los moderadores ven las acciones permitidas por la jerarquía. */
  moderation?: VoiceModeration;
  /** Estado de cifrado por userId; solo si estás dentro de un canal e2ee. */
  encryption?: Readonly<Record<string, EncryptionStatus>>;
  /** Nombre y avatar actuales de un usuario (de la lista de miembros); sin él, se usa el del estado de voz. */
  profileOf?: (userId: string) => { displayName: string; avatarId: string | null } | undefined;
}) {
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  if (participants.length === 0) return null;

  async function act(userId: string, action: VoiceAction) {
    if (!moderation) return;
    setBusy(`${userId}:${action}`);
    setError(null);
    try {
      await runAction(moderation.serverId, userId, action);
      // El resultado llega por VoiceStateChanged.
    } catch (e) {
      setError(moderationErrorText(e));
    } finally {
      setBusy(null);
    }
  }

  return (
    <>
      <ul className="voice-participants" aria-label={`Participantes en ${channelName}`}>
        {participants.map((p) => {
          const talking = speaking.has(p.userId) && !p.selfMute && !p.selfDeaf && !p.serverMuted;
          const profile = profileOf?.(p.userId);
          // El nombre de los miembros manda: el del estado de voz se fija al unirse y queda desfasado tras un renombrado.
          const name = profile?.displayName ?? p.displayName;
          const role = moderation?.roleOf(p.userId);
          const canMod = !!moderation && !!role && canModerate(moderation.actor, { id: p.userId, role });
          return (
            <li key={p.userId} data-testid="voice-participant" data-speaking={talking ? "true" : "false"}>
              <Avatar className={`avatar small${talking ? " speaking" : ""}`} userId={p.userId} avatarId={profile?.avatarId} name={name} />
              <span className="voice-who">
                <span className="voice-name">{name}{p.userId === currentUserId ? " (tú)" : ""}</span>
                <span className="voice-state" aria-hidden="true">{stateText(p, talking)}</span>
              </span>
              {talking && <span className="visually-hidden">Hablando</span>}
              {encryption && <EncryptionMark status={encryption[p.userId]} name={name} />}
              {p.screenSharing && <span className="live-badge" data-testid="live-badge">En vivo</span>}
              {p.screenSharing && p.userId !== currentUserId && onWatch && (
                <button type="button" className="icon" aria-label={`Ver la transmisión de ${name}`} onClick={() => onWatch(p.userId)}>Ver</button>
              )}
              {p.serverMuted && <ServerMutedIcon />}
              {p.selfDeaf ? <DeafenedIcon /> : p.selfMute ? <MutedIcon /> : null}
              {talking && <SpeakingBars />}
              {canMod && (
                <span className="voice-mod" role="group" aria-label={`Moderar a ${name}`}>
                  <button
                    type="button"
                    className="icon"
                    disabled={busy !== null}
                    aria-label={p.serverMuted ? `Quitar silencio de servidor a ${name}` : `Silenciar a ${name} en el servidor`}
                    onClick={() => void act(p.userId, p.serverMuted ? "unmute" : "mute")}
                  >
                    {p.serverMuted ? "Quitar silencio" : "Silenciar en el servidor"}
                  </button>
                  <button type="button" className="icon" disabled={busy !== null} aria-label={`Desconectar a ${name} de la voz`} onClick={() => void act(p.userId, "disconnect")}>
                    Desconectar
                  </button>
                  {p.screenSharing && (
                    <button type="button" className="icon" disabled={busy !== null} aria-label={`Cortar la pantalla de ${name}`} onClick={() => void act(p.userId, "stop-screen")}>
                      Cortar pantalla
                    </button>
                  )}
                </span>
              )}
            </li>
          );
        })}
      </ul>
      <Alert message={error} />
    </>
  );
}

/** Candado (cifrado), aviso de descifrado fallido o de medios sin cifrar. Sin estado aún (no publica nada): nada. */
function EncryptionMark({ status, name }: { status: EncryptionStatus | undefined; name: string }) {
  if (status === "encrypted") return <LockIcon label={`Cifrado de extremo a extremo con ${name}`} />;
  if (status === "failed") return <WarningIcon testId="decrypt-failed" label={`No se puede descifrar a ${name}: ¿contraseña distinta?`} />;
  if (status === "plain") return <WarningIcon testId="not-encrypted" label={`${name} emite sin cifrar: se ignora`} />;
  return null;
}
