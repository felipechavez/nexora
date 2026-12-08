/** Fuentes de pista de LiveKit (enum TrackSource del protocolo). */
const MICROPHONE = 2;
const SCREEN_SHARE = 3;

/** Lo que usamos de los permisos del participante local (ParticipantPermission de LiveKit). */
export interface PublishPermissions {
  canPublish?: boolean;
  /** Vacío = sin restricción por fuente. */
  canPublishSources?: readonly number[];
}

function allows(permissions: PublishPermissions | undefined, source: number): boolean {
  // Sin permisos conocidos (aún no llegaron) no se bloquea nada: lo decide el servidor al publicar.
  if (!permissions) return true;
  if (permissions.canPublish === false) return false;
  const sources = permissions.canPublishSources;
  return !sources || sources.length === 0 || sources.includes(source);
}

/** El silencio de servidor quita `microphone` de las fuentes publicables. */
export function canPublishMic(permissions: PublishPermissions | undefined): boolean {
  return allows(permissions, MICROPHONE);
}

export function canPublishScreen(permissions: PublishPermissions | undefined): boolean {
  return allows(permissions, SCREEN_SHARE);
}
