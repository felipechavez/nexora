import { useSyncExternalStore } from "react";
import { getSettings, isDesktop, setSettings, type DesktopSettings, type DesktopSettingsInput } from "./index";

/** Copia en memoria de los ajustes de escritorio, compartida por la voz, las notificaciones y la página de ajustes. */
export class DesktopSettingsStore {
  private current: DesktopSettings | null = null;
  private loading: Promise<void> | null = null;
  private readonly listeners = new Set<() => void>();

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  getSnapshot = (): DesktopSettings | null => this.current;

  private set(next: DesktopSettings | null): void {
    this.current = next;
    for (const listener of [...this.listeners]) listener();
  }

  /** Lee los ajustes del lado nativo (una sola vez mientras la petición está en vuelo). No hace nada en el navegador. */
  load(): Promise<void> {
    if (!isDesktop()) return Promise.resolve();
    this.loading ??= getSettings()
      .then((settings) => this.set(settings))
      .catch(() => undefined)
      .finally(() => {
        this.loading = null;
      });
    return this.loading;
  }

  /** Guarda y publica los ajustes aplicados. Rechaza con el mensaje del lado nativo si no se pudo (atajo en uso, etc.). */
  async save(input: DesktopSettingsInput): Promise<void> {
    const applied = await setSettings(input);
    if (applied) this.set(applied);
  }
}

export const desktopSettings = new DesktopSettingsStore();

/** Ajustes de escritorio (null en el navegador o mientras no han cargado). */
export function useDesktopSettings(): DesktopSettings | null {
  return useSyncExternalStore(desktopSettings.subscribe, desktopSettings.getSnapshot);
}
