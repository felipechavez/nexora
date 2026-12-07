import { ScreenSharePresets, Track } from "livekit-client";
import type { ScreenShareCaptureOptions, TrackPublishOptions } from "livekit-client";

/** Una transmisión de pantalla de la sala (la propia o la de otro participante). */
export interface ScreenStream {
  /** Identidad de LiveKit = ID de usuario. */
  userId: string;
  name: string;
  local: boolean;
  /** Publica también audio del sistema. */
  audio: boolean;
  /** Ya hay vídeo que mostrar (la propia siempre; la ajena, cuando llega la suscripción). */
  live: boolean;
}

/**
 * Captura de pantalla: 1080p a 15 fps (los fps bajos dejan ancho de banda a la nitidez), con `contentHint` «detail» para que el
 * navegador sacrifique fluidez y no legibilidad del texto. El audio del sistema se pide, pero solo Chrome/Edge lo dan.
 */
export const SCREEN_CAPTURE: ScreenShareCaptureOptions = {
  audio: true,
  systemAudio: "include",
  suppressLocalAudioPlayback: true,
  resolution: ScreenSharePresets.h1080fps15.resolution,
  contentHint: "detail",
};

/** Simulcast: la capa alta es la del encoding y las bajas las usa LiveKit con adaptiveStream cuando el visor es pequeño. */
export const SCREEN_PUBLISH: TrackPublishOptions = {
  simulcast: true,
  screenShareEncoding: ScreenSharePresets.h1080fps15.encoding,
  screenShareSimulcastLayers: [ScreenSharePresets.h360fps15, ScreenSharePresets.h720fps15],
};

export const SCREEN_NO_AUDIO_TEXT =
  "Se comparte solo el vídeo: tu navegador no ha capturado el audio del sistema. En Chrome o Edge (Windows) marca «Compartir audio» al elegir la pantalla.";
export const SCREEN_FAILED_TEXT = "No se pudo compartir la pantalla. Inténtalo de nuevo.";
export const SCREEN_UNSUPPORTED_TEXT = "Compartir pantalla no está disponible en este navegador (por ejemplo, en el móvil). Sí puedes ver las transmisiones de otros.";

export function supportsScreenShare(): boolean {
  return typeof navigator !== "undefined" && typeof navigator.mediaDevices?.getDisplayMedia === "function";
}

export function supportsFullscreen(): boolean {
  return typeof document !== "undefined" && document.fullscreenEnabled === true;
}

/** El usuario cerró el diálogo del navegador sin elegir nada: no es un fallo. */
export function isScreenShareCancel(error: unknown): boolean {
  const name = error instanceof Error ? error.name : "";
  return name === "NotAllowedError" || name === "AbortError" || name === "SecurityError";
}

/**
 * Qué pistas de otros se piden a LiveKit. El micrófono siempre; la pantalla (vídeo y su audio) solo de quien se está
 * mirando. Cualquier otra fuente (cámara, que no existe) no se pide.
 */
export function wantsSubscription(source: Track.Source, watched: boolean): boolean {
  if (source === Track.Source.Microphone) return true;
  if (source === Track.Source.ScreenShare || source === Track.Source.ScreenShareAudio) return watched;
  return false;
}
