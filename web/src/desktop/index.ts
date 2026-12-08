import { getTauri, invoke, listen } from "./bridge";

/** Ajustes de escritorio. Los guarda el lado nativo (un archivo en el directorio de configuración de la app). */
export interface DesktopSettings {
  /** Modo push-to-talk: el micrófono solo transmite mientras se mantiene el atajo. */
  pttEnabled: boolean;
  /** Atajo global, en formato `Ctrl+Alt+Space` (códigos de `KeyboardEvent.code`). */
  pttShortcut: string;
  /** El atajo está registrado de verdad en el sistema (otra aplicación puede tenerlo). */
  pttActive: boolean;
  notifyMentions: boolean;
  notifyAll: boolean;
  /** Iniciar con el sistema (arranca minimizado en la bandeja). */
  autostart: boolean;
}

export type DesktopSettingsInput = Omit<DesktopSettings, "pttActive">;

/** Los ajustes que se pueden enviar (sin el estado de solo lectura `pttActive`). */
export function toInput(settings: DesktopSettings): DesktopSettingsInput {
  const { pttEnabled, pttShortcut, notifyMentions, notifyAll, autostart } = settings;
  return { pttEnabled, pttShortcut, notifyMentions, notifyAll, autostart };
}

/** ¿Se ejecuta dentro de la app de escritorio? En el navegador, nunca. */
export function isDesktop(): boolean {
  return getTauri() !== null;
}

/** Atajo global de push-to-talk: `true` al pulsarlo y `false` al soltarlo. */
export function onPushToTalk(handler: (pressed: boolean) => void): () => void {
  return listen<{ pressed: boolean }>("ptt", (payload) => handler(payload.pressed === true));
}

/** «Silenciar/Activar micro» del menú de la bandeja. */
export function onTrayToggleMute(handler: () => void): () => void {
  return listen<unknown>("tray-toggle-mute", () => handler());
}

/** «Salir» del menú de la bandeja: la web cierra la voz y después llama a `quitApp`. */
export function onQuitRequested(handler: () => void): () => void {
  return listen<unknown>("quit-requested", () => handler());
}

/** Actualización de la aplicación ya descargada y con la firma verificada, a la espera de instalarse. */
export interface PendingUpdate {
  version: string;
}

/** Hay una actualización lista (la descarga y verifica el lado nativo; la web solo recibe el aviso). */
export function onUpdateAvailable(handler: (update: PendingUpdate) => void): () => void {
  return listen<{ version?: unknown }>("update-available", (payload) => {
    if (typeof payload?.version === "string") handler({ version: payload.version });
  });
}

/** «Actualizar y reiniciar» del menú de la bandeja: la web cierra la voz y después llama a `installUpdate`. */
export function onInstallUpdateRequested(handler: () => void): () => void {
  return listen<unknown>("install-update-requested", () => handler());
}

/** Actualización pendiente ahora mismo (por si el aviso llegó antes de que la web escuchara), o `null`. */
export async function getPendingUpdate(): Promise<PendingUpdate | null> {
  if (!isDesktop()) return null;
  const update = await invoke<PendingUpdate | null>("get_pending_update");
  return update && typeof update.version === "string" ? { version: update.version } : null;
}

/** Instala la actualización pendiente y reinicia la aplicación. Rechaza con un mensaje legible si no se pudo. */
export async function installUpdate(): Promise<void> {
  if (isDesktop()) await invoke<void>("install_update");
}

/** Ajustes actuales, o `null` en el navegador. */
export async function getSettings(): Promise<DesktopSettings | null> {
  return isDesktop() ? invoke<DesktopSettings>("get_settings") : null;
}

/** Guarda los ajustes y devuelve los aplicados, o `null` en el navegador. Rechaza con un mensaje legible (p. ej. atajo en uso). */
export async function setSettings(settings: DesktopSettingsInput): Promise<DesktopSettings | null> {
  return isDesktop() ? invoke<DesktopSettings>("set_settings", { settings }) : null;
}

/** Cambia solo el atajo de push-to-talk (conserva el resto de ajustes). */
export async function setPushToTalkShortcut(pttShortcut: string): Promise<DesktopSettings | null> {
  const current = await getSettings();
  if (!current) return null;
  return setSettings({ ...toInput(current), pttShortcut });
}

/** Notificación nativa. Solo título y cuerpo en texto plano (nunca el contenido de los mensajes). No hace nada en el navegador. */
export async function notify(title: string, body: string): Promise<void> {
  if (isDesktop()) await invoke<void>("notify", { title, body });
}

/** Refleja el estado de la voz en el menú de la bandeja. Sin esperar respuesta ni fallar. */
export function setTrayMuteState(state: { inCall: boolean; muted: boolean }): void {
  if (isDesktop()) void invoke<void>("set_tray_state", state).catch(() => undefined);
}

/** Cierra la aplicación de verdad (el menú «Salir» de la bandeja). */
export async function quitApp(): Promise<void> {
  if (isDesktop()) await invoke<void>("quit_app").catch(() => undefined);
}
