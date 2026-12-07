export type DeviceKind = "audioinput" | "audiooutput";

const KEYS: Record<DeviceKind, string> = {
  audioinput: "nexora.voice.input",
  audiooutput: "nexora.voice.output",
};

/** Solo se guarda el deviceId elegido (no es un dato sensible). Un almacenamiento bloqueado no debe romper la voz. */
export function loadDevice(kind: DeviceKind): string | null {
  try {
    return localStorage.getItem(KEYS[kind]);
  } catch {
    return null;
  }
}

export function saveDevice(kind: DeviceKind, deviceId: string | null): void {
  try {
    if (deviceId) localStorage.setItem(KEYS[kind], deviceId);
    else localStorage.removeItem(KEYS[kind]);
  } catch {
    // Sin almacenamiento: la elección vale solo para esta sesión.
  }
}

/** Elegir altavoz exige `setSinkId` (no está en Firefox ni Safari). */
export function supportsOutputSelection(): boolean {
  return typeof HTMLMediaElement !== "undefined" && "setSinkId" in HTMLMediaElement.prototype;
}
