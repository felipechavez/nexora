import type { ModerationAction, ModerationEntry } from "../api/types";

const ACTION_TEXT: Record<ModerationAction, string> = {
  Kick: "expulsó a",
  Ban: "vetó a",
  Unban: "levantó el veto a",
  DeleteMessage: "borró un mensaje de",
  VoiceMute: "silenció en el servidor a",
  VoiceUnmute: "quitó el silencio de servidor a",
  VoiceDisconnect: "desconectó de la voz a",
  VoiceStopScreen: "cortó la pantalla compartida de",
};

/** Acción del registro en español; una acción desconocida (backend más nuevo) se muestra tal cual, sin romper la lista. */
export function actionText(action: string): string {
  return (ACTION_TEXT as Record<string, string | undefined>)[action] ?? action;
}

/** «Ana expulsó a Luis», con los nombres que vienen de la API (los usuarios borrados pueden no tener nombre). */
export function describeEntry(entry: Pick<ModerationEntry, "action" | "actorName" | "targetName">): string {
  const actor = entry.actorName || "Alguien";
  const target = entry.targetName || "un usuario";
  return `${actor} ${actionText(entry.action)} ${target}`;
}
