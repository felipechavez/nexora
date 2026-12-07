import type { VoiceChannelSnapshot, VoiceParticipant } from "../api/types";

/** Estado de un canal de voz tal y como lo difunde la API. */
export interface VoiceChannelState extends VoiceChannelSnapshot {
  serverId: string;
}

/** Estado de voz por canal. Los ID de canal son únicos, así que no hace falta anidar por servidor. */
export type VoiceStates = Readonly<Record<string, VoiceChannelState>>;

export const emptyVoiceStates: VoiceStates = {};

const NO_PARTICIPANTS: VoiceParticipant[] = [];

/**
 * Aplica el estado COMPLETO de un canal (evento `VoiceStateChanged` o un elemento de `GET /voice`).
 * Se descarta si su `version` es menor o igual a la que ya se tiene: es idempotente y tolera
 * eventos desordenados o repetidos. Devuelve el mismo objeto si no cambia nada.
 * El orden de los participantes es el de la API (orden de entrada) y no se reordena.
 */
export function applyVoiceState(states: VoiceStates, next: VoiceChannelState): VoiceStates {
  const current = states[next.channelId];
  if (current && next.version <= current.version) return states;
  return { ...states, [next.channelId]: { ...next, participants: next.participants ?? NO_PARTICIPANTS } };
}

/** Respuesta de `GET /voice` de un servidor: cada canal se aplica con la misma regla de versiones. */
export function applyVoiceSnapshot(states: VoiceStates, serverId: string, items: readonly VoiceChannelSnapshot[]): VoiceStates {
  return items.reduce((acc, item) => applyVoiceState(acc, { ...item, serverId }), states);
}

/** Olvida un canal borrado. */
export function removeVoiceChannel(states: VoiceStates, channelId: string): VoiceStates {
  if (!(channelId in states)) return states;
  const rest = { ...states };
  delete rest[channelId];
  return rest;
}

export function participantsOf(states: VoiceStates, channelId: string): readonly VoiceParticipant[] {
  return states[channelId]?.participants ?? NO_PARTICIPANTS;
}
