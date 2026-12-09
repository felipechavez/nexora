import type { HubConnection } from "@microsoft/signalr";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { getAccessToken, onSessionLost, resetSessionForTests, setAccessToken } from "../api/session";
import { json, removeLocks } from "../testing/fakeApi";
import { RealtimeClient } from "./client";

/** HubConnection simulada: guarda los manejadores para dispararlos a mano. */
class FakeHub {
  handlers = new Map<string, (payload: unknown) => void>();
  onClose: (() => void) | null = null;
  onReconnecting: (() => void) | null = null;
  onReconnected: (() => void) | null = null;
  starts = 0;
  failStarts = 0;
  failWith: unknown = new Error("sin conexión");
  stopped = false;
  invoked: unknown[][] = [];

  on(name: string, handler: (payload: unknown) => void) { this.handlers.set(name, handler); }
  onclose(cb: () => void) { this.onClose = cb; }
  onreconnecting(cb: () => void) { this.onReconnecting = cb; }
  onreconnected(cb: () => void) { this.onReconnected = cb; }
  async start() {
    this.starts++;
    if (this.failStarts > 0) { this.failStarts--; throw this.failWith; }
  }
  async stop() { this.stopped = true; }
  async invoke(...args: unknown[]) { this.invoked.push(args); }
  emit(name: string, payload: unknown) { this.handlers.get(name)?.(payload); }
}

function setup() {
  const hub = new FakeHub();
  const client = new RealtimeClient(() => hub as unknown as HubConnection);
  return { hub, client };
}

describe("RealtimeClient", () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it("emite Ready y marca la conexión como lista; la reconexión lo repite con reconnected=true", async () => {
    const { hub, client } = setup();
    const ready = vi.fn();
    client.on("Ready", ready);
    client.start();
    await vi.advanceTimersByTimeAsync(0);

    hub.emit("Ready", { serverIds: ["s1"] });
    expect(client.getState()).toEqual({ status: "connected", ready: true });
    expect(ready).toHaveBeenLastCalledWith({ serverIds: ["s1"], reconnected: false });

    hub.onReconnecting?.();
    expect(client.getState()).toEqual({ status: "reconnecting", ready: false });
    hub.onReconnected?.();
    hub.emit("Ready", { serverIds: ["s1"] });
    expect(ready).toHaveBeenLastCalledWith({ serverIds: ["s1"], reconnected: true });
    expect(client.getState().ready).toBe(true);
  });

  it("si el servidor cierra la conexión (token caducado) y no hay reconexión automática, vuelve a iniciarla tras 1 s", async () => {
    const { hub, client } = setup();
    client.start();
    await vi.advanceTimersByTimeAsync(0);
    hub.emit("Ready", { serverIds: [] });
    expect(hub.starts).toBe(1);

    hub.failStarts = 1;
    hub.onClose?.();
    expect(client.getState()).toEqual({ status: "reconnecting", ready: false });

    await vi.advanceTimersByTimeAsync(999);
    expect(hub.starts).toBe(1); // ni un intento antes de la espera
    await vi.advanceTimersByTimeAsync(1);
    expect(hub.starts).toBe(2); // falla
    await vi.advanceTimersByTimeAsync(2000); // el fallo duplica la espera
    expect(hub.starts).toBe(3); // conecta

    // El Ready de la nueva conexión dispara la recarga de lo que pudo perderse.
    const ready = vi.fn();
    client.on("Ready", ready);
    hub.emit("Ready", { serverIds: [] });
    expect(ready).toHaveBeenCalledWith({ serverIds: [], reconnected: true });
    expect(client.getState().ready).toBe(true);
  });

  it("si el servidor acepta y cierra al instante, la espera crece (1, 2, 4 s) en vez de formar un bucle", async () => {
    const { hub, client } = setup();
    client.start();
    await vi.advanceTimersByTimeAsync(0);
    hub.emit("Ready", { serverIds: [] });

    for (const wait of [1000, 2000, 4000]) {
      const before = hub.starts;
      hub.onClose?.(); // cierra enseguida, sin aguantar 10 s
      await vi.advanceTimersByTimeAsync(wait - 1);
      expect(hub.starts).toBe(before);
      await vi.advanceTimersByTimeAsync(1);
      expect(hub.starts).toBe(before + 1);
      hub.emit("Ready", { serverIds: [] });
    }
  });

  it("tras una conexión que aguantó más de 10 s, el backoff vuelve a 1 s", async () => {
    const { hub, client } = setup();
    client.start();
    await vi.advanceTimersByTimeAsync(0);
    hub.emit("Ready", { serverIds: [] });
    hub.onClose?.();
    await vi.advanceTimersByTimeAsync(1000);
    hub.emit("Ready", { serverIds: [] });
    hub.onClose?.(); // segundo cierre rápido: 2 s
    await vi.advanceTimersByTimeAsync(2000);
    hub.emit("Ready", { serverIds: [] });

    await vi.advanceTimersByTimeAsync(10_000); // conexión estable
    const before = hub.starts;
    hub.onClose?.();
    await vi.advanceTimersByTimeAsync(1000);
    expect(hub.starts).toBe(before + 1);
  });

  it("reintenta el inicio fallido de la primera conexión", async () => {
    const { hub, client } = setup();
    hub.failStarts = 1;
    client.start();
    await vi.advanceTimersByTimeAsync(0);
    expect(client.getState().status).toBe("reconnecting");
    await vi.advanceTimersByTimeAsync(1000);
    expect(hub.starts).toBe(2);
  });

  it("al detener (cierre de sesión) no vuelve a conectar", async () => {
    const { hub, client } = setup();
    client.start();
    await vi.advanceTimersByTimeAsync(0);
    client.stop();
    expect(hub.stopped).toBe(true);
    hub.onClose?.();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(hub.starts).toBe(1);
  });

  it("el cierre de sesión cancela los reintentos pendientes", async () => {
    const { hub, client } = setup();
    hub.failStarts = 5;
    client.start();
    await vi.advanceTimersByTimeAsync(0);
    client.stop();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(hub.starts).toBe(1);
  });

  it("un manejador que falla no corta a los demás", async () => {
    const { hub, client } = setup();
    vi.spyOn(console, "error").mockImplementation(() => undefined);
    const ok = vi.fn();
    client.on("PresenceChanged", () => { throw new Error("fallo"); });
    client.on("PresenceChanged", ok);
    client.start();
    await vi.advanceTimersByTimeAsync(0);
    hub.emit("PresenceChanged", { userId: "u", online: true });
    expect(ok).toHaveBeenCalled();
  });

  it("Typing solo se invoca con la conexión lista", async () => {
    const { hub, client } = setup();
    client.start();
    await vi.advanceTimersByTimeAsync(0);
    client.typing("s", "c");
    expect(hub.invoked).toHaveLength(0);
    hub.emit("Ready", { serverIds: [] });
    client.typing("s", "c");
    expect(hub.invoked).toEqual([["Typing", "s", "c"]]);
  });

  describe("401 al negociar (el stamp de la sesión cambió)", () => {
    /** Error que SignalR lanza cuando la negociación responde 401. */
    const unauthorized = Object.assign(new Error("Unauthorized"), { statusCode: 401 });

    beforeEach(() => {
      resetSessionForTests();
      removeLocks();
    });
    afterEach(() => vi.unstubAllGlobals());

    it("fuerza un refresh una sola vez y reconecta de inmediato con el token nuevo", async () => {
      const refresh = vi.fn(async () => json({ accessToken: "nuevo", expiresIn: 900, user: { id: "u1", displayName: "Ana", email: "ana@example.com", avatarId: null } }));
      vi.stubGlobal("fetch", refresh);
      setAccessToken("viejo");
      const lost = vi.fn();
      onSessionLost(lost);
      const hub = new FakeHub();
      hub.failStarts = 1;
      hub.failWith = unauthorized;
      const client = new RealtimeClient(() => hub as unknown as HubConnection);

      client.start();
      await vi.advanceTimersByTimeAsync(0);

      expect(refresh).toHaveBeenCalledTimes(1);
      expect(getAccessToken()).toBe("nuevo");
      expect(hub.starts).toBe(2); // sin esperar el backoff
      expect(lost).not.toHaveBeenCalled();
    });

    it("si el refresh es rechazado con 401 cierra la sesión y no reintenta", async () => {
      vi.stubGlobal("fetch", vi.fn(async () => json({ title: "Sesión no válida" }, 401)));
      setAccessToken("viejo");
      const lost = vi.fn();
      onSessionLost(lost);
      const hub = new FakeHub();
      hub.failStarts = 10;
      hub.failWith = unauthorized;
      const client = new RealtimeClient(() => hub as unknown as HubConnection);

      client.start();
      await vi.advanceTimersByTimeAsync(60_000);

      expect(lost).toHaveBeenCalledTimes(1);
      expect(getAccessToken()).toBeNull();
      expect(hub.starts).toBe(1);
    });

    it("si tras refrescar vuelve a dar 401 cierra la sesión: un solo refresh y sin bucle", async () => {
      const onUnauthorized = vi.fn(async () => "refreshed" as const);
      const lost = vi.fn();
      onSessionLost(lost);
      const hub = new FakeHub();
      hub.failStarts = 10;
      hub.failWith = unauthorized;
      const client = new RealtimeClient(() => hub as unknown as HubConnection, onUnauthorized);

      client.start();
      await vi.advanceTimersByTimeAsync(60_000);

      expect(onUnauthorized).toHaveBeenCalledTimes(1);
      expect(hub.starts).toBe(2);
      expect(lost).toHaveBeenCalledTimes(1);
    });

    it("si el refresh forzado falla por red, reintenta con espera y vuelve a refrescar en el siguiente 401", async () => {
      const outcomes = ["failed", "refreshed"] as const;
      const onUnauthorized = vi.fn(async () => outcomes[Math.min(onUnauthorized.mock.calls.length - 1, 1)]!);
      const lost = vi.fn();
      onSessionLost(lost);
      const hub = new FakeHub();
      hub.failStarts = 2;
      hub.failWith = unauthorized;
      const client = new RealtimeClient(() => hub as unknown as HubConnection, onUnauthorized);

      client.start();
      await vi.advanceTimersByTimeAsync(0);
      expect(hub.starts).toBe(1); // sin reintento inmediato tras el fallo transitorio
      await vi.advanceTimersByTimeAsync(1000);
      expect(onUnauthorized).toHaveBeenCalledTimes(2);
      expect(hub.starts).toBe(3); // el segundo refresh sí reintenta de inmediato y conecta
      expect(lost).not.toHaveBeenCalled();
    });

    it("un fallo de red al refrescar no cierra la sesión: se sigue reintentando", async () => {
      vi.stubGlobal("fetch", vi.fn(async () => { throw new TypeError("Failed to fetch"); }));
      setAccessToken("viejo");
      const lost = vi.fn();
      onSessionLost(lost);
      const hub = new FakeHub();
      hub.failStarts = 1;
      hub.failWith = unauthorized;
      const client = new RealtimeClient(() => hub as unknown as HubConnection);

      client.start();
      await vi.advanceTimersByTimeAsync(5000);

      expect(lost).not.toHaveBeenCalled();
      expect(hub.starts).toBeGreaterThan(1);
    });
  });
});
