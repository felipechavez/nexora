import { afterEach, describe, expect, it, vi } from "vitest";
import {
  getPendingUpdate, getSettings, installUpdate, isDesktop, onInstallUpdateRequested, onUpdateAvailable, notify, onPushToTalk, onQuitRequested, onTrayToggleMute, quitApp, setPushToTalkShortcut, setSettings,
  setTrayMuteState, type DesktopSettings,
} from "./index";
import { DesktopSettingsStore } from "./settingsStore";

const SETTINGS: DesktopSettings = {
  pttEnabled: false, pttShortcut: "Ctrl+Alt+Space", pttActive: false, notifyMentions: true, notifyAll: false, autostart: false,
};

type Handler = (event: { payload: unknown }) => void;

/** Simula `window.__TAURI__` (withGlobalTauri). */
function fakeTauri(invoke: (command: string, args?: Record<string, unknown>) => unknown = () => SETTINGS) {
  const handlers = new Map<string, Handler>();
  const unlisten = vi.fn();
  const api = {
    core: { invoke: vi.fn(async (command: string, args?: Record<string, unknown>) => invoke(command, args)) },
    event: {
      listen: vi.fn(async (name: string, handler: Handler) => {
        handlers.set(name, handler);
        return unlisten;
      }),
    },
  };
  window.__TAURI__ = api as unknown as typeof window.__TAURI__;
  return { api, handlers, unlisten };
}

afterEach(() => {
  delete window.__TAURI__;
});

describe("puente de escritorio en el navegador", () => {
  it("todo es un no-op sin window.__TAURI__", async () => {
    expect(isDesktop()).toBe(false);
    expect(await getSettings()).toBeNull();
    expect(await setSettings({ ...SETTINGS })).toBeNull();
    expect(await setPushToTalkShortcut("Ctrl+Alt+KeyP")).toBeNull();
    await expect(notify("t", "b")).resolves.toBeUndefined();
    await expect(quitApp()).resolves.toBeUndefined();
    expect(await getPendingUpdate()).toBeNull();
    await expect(installUpdate()).resolves.toBeUndefined();
    expect(() => setTrayMuteState({ inCall: true, muted: false })).not.toThrow();
    const stop = onPushToTalk(() => undefined);
    expect(() => stop()).not.toThrow();
  });

  it("no confunde un window.__TAURI__ incompleto con escritorio", () => {
    window.__TAURI__ = {} as unknown as typeof window.__TAURI__;
    expect(isDesktop()).toBe(false);
  });
});

describe("puente de escritorio con Tauri", () => {
  it("detecta el escritorio y llama a los comandos propios", async () => {
    const { api } = fakeTauri();
    expect(isDesktop()).toBe(true);
    expect(await getSettings()).toEqual(SETTINGS);
    expect(api.core.invoke).toHaveBeenCalledWith("get_settings", undefined);
    await notify("Nexora", "Ana te ha mencionado en #general");
    expect(api.core.invoke).toHaveBeenCalledWith("notify", { title: "Nexora", body: "Ana te ha mencionado en #general" });
    await quitApp();
    expect(api.core.invoke).toHaveBeenCalledWith("quit_app", undefined);
  });

  it("setSettings no envía pttActive y setPushToTalkShortcut conserva el resto", async () => {
    const { api } = fakeTauri((command) => (command === "get_settings" ? { ...SETTINGS, notifyAll: true, pttActive: true } : SETTINGS));
    await setPushToTalkShortcut("Ctrl+Shift+KeyP");
    expect(api.core.invoke).toHaveBeenLastCalledWith("set_settings", {
      settings: { pttEnabled: false, pttShortcut: "Ctrl+Shift+KeyP", notifyMentions: true, notifyAll: true, autostart: false },
    });
  });

  it("un error de Rust llega como Error con su mensaje", async () => {
    fakeTauri(() => {
      throw "El atajo no es válido.";
    });
    await expect(setSettings({ ...SETTINGS })).rejects.toThrow("El atajo no es válido.");
  });

  it("setTrayMuteState no falla aunque el comando falle", async () => {
    const { api } = fakeTauri(() => {
      throw "x";
    });
    setTrayMuteState({ inCall: true, muted: true });
    await vi.waitFor(() => expect(api.core.invoke).toHaveBeenCalledWith("set_tray_state", { inCall: true, muted: true }));
  });

  it("los eventos del lado nativo llegan a los manejadores y se pueden soltar", async () => {
    const { handlers, unlisten } = fakeTauri();
    const ptt = vi.fn();
    const mute = vi.fn();
    const quit = vi.fn();
    const stop = onPushToTalk(ptt);
    onTrayToggleMute(mute);
    onQuitRequested(quit);
    await vi.waitFor(() => expect(handlers.size).toBe(3));
    handlers.get("ptt")!({ payload: { pressed: true } });
    handlers.get("ptt")!({ payload: { pressed: false } });
    handlers.get("tray-toggle-mute")!({ payload: null });
    handlers.get("quit-requested")!({ payload: null });
    expect(ptt.mock.calls).toEqual([[true], [false]]);
    expect(mute).toHaveBeenCalledOnce();
    expect(quit).toHaveBeenCalledOnce();
    await Promise.resolve();
    stop();
    expect(unlisten).toHaveBeenCalledOnce();
  });

  it("la actualización: aviso, consulta de la pendiente e instalación", async () => {
    const { api, handlers } = fakeTauri((command) => (command === "get_pending_update" ? { version: "0.2.0" } : undefined));
    const available = vi.fn();
    const requested = vi.fn();
    onUpdateAvailable(available);
    onInstallUpdateRequested(requested);
    await vi.waitFor(() => expect(handlers.size).toBe(2));
    handlers.get("update-available")!({ payload: { version: "0.2.0" } });
    handlers.get("update-available")!({ payload: { version: 3 } }); // un aviso mal formado se ignora
    handlers.get("install-update-requested")!({ payload: null });
    expect(available.mock.calls).toEqual([[{ version: "0.2.0" }]]);
    expect(requested).toHaveBeenCalledOnce();
    expect(await getPendingUpdate()).toEqual({ version: "0.2.0" });
    await installUpdate();
    expect(api.core.invoke).toHaveBeenCalledWith("install_update", undefined);
  });

  it("sin actualización pendiente y con un error de instalación", async () => {
    fakeTauri((command) => {
      if (command === "install_update") throw "No hay ninguna actualización lista para instalar.";
      return null;
    });
    expect(await getPendingUpdate()).toBeNull();
    await expect(installUpdate()).rejects.toThrow("No hay ninguna actualización lista");
  });

  it("soltar antes de que listen responda también deja de escuchar", async () => {
    const { unlisten } = fakeTauri();
    onPushToTalk(() => undefined)();
    await vi.waitFor(() => expect(unlisten).toHaveBeenCalledOnce());
  });
});

describe("DesktopSettingsStore", () => {
  it("carga una vez, publica los ajustes aplicados y avisa a los suscriptores", async () => {
    const { api } = fakeTauri((command, args) =>
      command === "set_settings" ? { ...SETTINGS, ...(args!.settings as object), pttActive: true } : SETTINGS,
    );
    const store = new DesktopSettingsStore();
    const listener = vi.fn();
    store.subscribe(listener);
    await Promise.all([store.load(), store.load()]);
    expect(api.core.invoke).toHaveBeenCalledTimes(1);
    expect(store.getSnapshot()).toEqual(SETTINGS);
    await store.save({ pttEnabled: true, pttShortcut: "F9", notifyMentions: true, notifyAll: false, autostart: false });
    expect(store.getSnapshot()).toMatchObject({ pttEnabled: true, pttShortcut: "F9", pttActive: true });
    expect(listener).toHaveBeenCalledTimes(2);
  });

  it("si falla el guardado, los ajustes no cambian y el error sube", async () => {
    fakeTauri((command) => {
      if (command === "set_settings") throw "No se pudo registrar el atajo.";
      return SETTINGS;
    });
    const store = new DesktopSettingsStore();
    await store.load();
    await expect(store.save({ ...SETTINGS, pttEnabled: true })).rejects.toThrow("No se pudo registrar el atajo.");
    expect(store.getSnapshot()).toEqual(SETTINGS);
  });

  it("en el navegador no carga nada", async () => {
    const store = new DesktopSettingsStore();
    await store.load();
    expect(store.getSnapshot()).toBeNull();
  });
});
