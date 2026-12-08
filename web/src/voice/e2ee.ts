import { CryptorErrorReason, ExternalE2EEKeyProvider, isE2EESupported } from "livekit-client";

/**
 * Cifrado de extremo a extremo de la voz y la pantalla. La clave sale de una contraseña por canal que los participantes
 * acuerdan fuera de la aplicación: solo existe en memoria de esta pestaña y NUNCA se envía a la API ni a LiveKit (no va en
 * el token, ni en metadatos, ni en el almacenamiento, ni en la consola).
 */

/** Mínimo razonable: la clave se deriva con PBKDF2 (600 000 iteraciones), pero una contraseña corta se adivina igualmente. */
export const MIN_PASSWORD_LENGTH = 10;
export const MAX_PASSWORD_LENGTH = 200;

export const E2EE_UNSUPPORTED_TEXT =
  "Este canal está cifrado de extremo a extremo y tu navegador no lo admite. Usa una versión reciente de Chrome, Edge, Firefox o Safari.";
export const E2EE_PASSWORD_REQUIRED_TEXT = "Este canal está cifrado de extremo a extremo: hace falta la contraseña del canal para entrar.";
export const E2EE_SETUP_FAILED_TEXT = "No se pudo activar el cifrado de extremo a extremo, así que no se ha entrado al canal.";
export const E2EE_NOT_ENCRYPTED_TEXT = "No se publica nada: el cifrado de extremo a extremo no está activo en tu conexión.";
export const E2EE_MODE_CHANGED_TEXT = "Un administrador ha cambiado el cifrado de extremo a extremo de este canal: vuelve a entrar.";

/** Un problema de la contraseña para el cliente (el servidor nunca la valida: no la conoce). */
export function passwordProblem(password: string): string | null {
  if (password.length < MIN_PASSWORD_LENGTH) return `La contraseña debe tener al menos ${MIN_PASSWORD_LENGTH} caracteres.`;
  if (password.length > MAX_PASSWORD_LENGTH) return `La contraseña no puede superar los ${MAX_PASSWORD_LENGTH} caracteres.`;
  return null;
}

/**
 * Sal de la derivación de la clave (una por canal). Se usa en dos pasos: como sal de nuestro PBKDF2 (ver `deriveSecret`) y como
 * `ratchetSalt` del proveedor, que `setKey(ArrayBuffer)` usa como sal del HKDF que obtiene la clave de AES. La misma contraseña
 * en dos canales da claves distintas. La sal no es secreta; solo evita claves idénticas y tablas precalculadas compartidas.
 */
export function e2eeSalt(channelId: string): string {
  return `nexora-e2ee-v1:${channelId}`;
}

/** Lo que `Room` necesita para cifrar: el proveedor de claves (con la contraseña ya puesta) y el worker que cifra. */
export interface E2eeKit {
  keyProvider: ExternalE2EEKeyProvider;
  worker: Worker;
}

/** Descarta el worker de una sala que no llegó a crearse. */
export function disposeKit(kit: E2eeKit | null): void {
  kit?.worker.terminate();
}

/** El navegador puede cifrar los medios (inserted streams o RTCRtpScriptTransform). */
export function supportsE2ee(): boolean {
  return isE2EESupported();
}

/** Iteraciones de PBKDF2-SHA256 (recomendación de OWASP para PBKDF2-HMAC-SHA256). La librería solo aplica 100 000. */
export const PBKDF2_ITERATIONS = 600_000;

/**
 * Deriva 256 bits de la contraseña con PBKDF2-SHA256 y la sal del canal. `crypto.subtle.deriveBits` se ejecuta fuera del hilo
 * principal: no bloquea la interfaz. El resultado (no la contraseña) es lo que recibe `setKey(ArrayBuffer)`, que aplica HKDF.
 */
export async function deriveSecret(channelId: string, password: string): Promise<ArrayBuffer> {
  const encoder = new TextEncoder();
  const material = await crypto.subtle.importKey("raw", encoder.encode(password), "PBKDF2", false, ["deriveBits"]);
  return crypto.subtle.deriveBits(
    { name: "PBKDF2", hash: "SHA-256", salt: encoder.encode(e2eeSalt(channelId)), iterations: PBKDF2_ITERATIONS },
    material,
    256,
  );
}

/** `ratchetSalt` es la sal del HKDF de `setKey(ArrayBuffer)` (verificado en el código de livekit-client 2.26.2). */
export function createKeyProvider(channelId: string): ExternalE2EEKeyProvider {
  return new ExternalE2EEKeyProvider({ ratchetSalt: e2eeSalt(channelId), ratchetWindowSize: 0 });
}

/**
 * Crea el proveedor de claves de un canal. `ratchetWindowSize: 0` desactiva el «ratchet» automático: con una contraseña
 * distinta no debe probar claves derivadas; el fallo de descifrado se muestra tal cual.
 */
export async function createE2eeKit(channelId: string, password: string): Promise<E2eeKit> {
  const keyProvider = createKeyProvider(channelId);
  await keyProvider.setKey(await deriveSecret(channelId, password));
  // El worker lo genera Vite como un archivo propio servido desde el mismo origen.
  const worker = new Worker(new URL("livekit-client/e2ee-worker", import.meta.url), { type: "module" });
  return { keyProvider, worker };
}

/** Estado de cifrado de un participante tal y como lo ve esta pestaña. */
export type EncryptionStatus = "encrypted" | "plain" | "failed";

interface PublicationLike {
  isEncrypted: boolean;
}

/**
 * - `failed`: el descifrado de sus pistas falla (contraseña distinta).
 * - `plain`: publica alguna pista sin cifrar (un cliente que no respeta el modo del canal).
 * - `encrypted`: todas sus pistas van cifradas.
 * - `undefined`: aún no publica nada, no hay nada que juzgar.
 */
export function remoteStatus(publications: Iterable<PublicationLike>, failed: boolean): EncryptionStatus | undefined {
  if (failed) return "failed";
  let count = 0;
  for (const p of publications) {
    count++;
    if (!p.isEncrypted) return "plain";
  }
  return count > 0 ? "encrypted" : undefined;
}

/**
 * ¿Es un fallo de clave? El worker manda los errores como `Error` con el motivo en el mensaje («InvalidKey: …», «MissingKey: …»,
 * «InternalError: …»). Solo los dos primeros indican una contraseña distinta; los internos (p. ej. una pista aún sin transformar)
 * no deben acusar a nadie.
 */
export function isKeyError(error: Error): boolean {
  const reason = (error as { reason?: unknown }).reason;
  if (reason === CryptorErrorReason.InvalidKey || reason === CryptorErrorReason.MissingKey) return true;
  return /^(InvalidKey|MissingKey):/.test(error.message);
}

/** Texto del aviso de descifrado. */
export function decryptFailureText(name: string): string {
  return `No se puede descifrar a ${name}: ¿contraseña distinta?`;
}
