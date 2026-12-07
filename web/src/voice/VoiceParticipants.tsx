import type { VoiceParticipant } from "../api/types";
import { DeafenedIcon, MutedIcon } from "./icons";

/** Quién está en un canal de voz, con silencio, ensordecido e indicador de quién habla. */
export function VoiceParticipants({ channelName, participants, speaking, currentUserId, onWatch }: {
  channelName: string;
  participants: readonly VoiceParticipant[];
  speaking: ReadonlySet<string>;
  currentUserId: string | undefined;
  /** «Ver» en la marca de transmisión de otro participante. */
  onWatch?: (userId: string) => void;
}) {
  if (participants.length === 0) return null;
  return (
    <ul className="voice-participants" aria-label={`Participantes en ${channelName}`}>
      {participants.map((p) => {
        const talking = speaking.has(p.userId) && !p.selfMute && !p.selfDeaf;
        return (
          <li key={p.userId} data-testid="voice-participant" data-speaking={talking ? "true" : "false"}>
            <span className={`avatar small${talking ? " speaking" : ""}`} aria-hidden="true">{p.displayName.charAt(0).toUpperCase()}</span>
            <span className="member-name">{p.displayName}{p.userId === currentUserId ? " (tú)" : ""}</span>
            {talking && <span className="visually-hidden">Hablando</span>}
            {p.screenSharing && <span className="live-badge" data-testid="live-badge">En vivo</span>}
            {p.screenSharing && p.userId !== currentUserId && onWatch && (
              <button type="button" className="icon" aria-label={`Ver la transmisión de ${p.displayName}`} onClick={() => onWatch(p.userId)}>Ver</button>
            )}
            {p.selfDeaf ? <DeafenedIcon /> : p.selfMute ? <MutedIcon /> : null}
          </li>
        );
      })}
    </ul>
  );
}
