import type { VoiceParticipant } from "../api/types";
import { DeafenedIcon, MutedIcon } from "./icons";

/** Quién está en un canal de voz, con silencio, ensordecido e indicador de quién habla. */
export function VoiceParticipants({ channelName, participants, speaking, currentUserId }: {
  channelName: string;
  participants: readonly VoiceParticipant[];
  speaking: ReadonlySet<string>;
  currentUserId: string | undefined;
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
            {p.selfDeaf ? <DeafenedIcon /> : p.selfMute ? <MutedIcon /> : null}
          </li>
        );
      })}
    </ul>
  );
}
