import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createRefreshServer, removeLocks } from "../testing/fakeApi";

async function loadTab() {
  vi.resetModules();
  return import("../api/session");
}

/** JWT de prueba construido en el momento (sin firma válida): solo importa `exp`. */
function fakeJwt(expiresInMs: number): string {
  const encode = (value: object) => btoa(JSON.stringify(value)).replace(/=+$/, "");
  return [encode({ alg: "none" }), encode({ exp: Math.floor((Date.now() + expiresInMs) / 1000) }), "firma"].join(".");
}

describe("token del tiempo real", () => {
  beforeEach(() => removeLocks());
  afterEach(() => {
    vi.unstubAllGlobals();
    removeLocks();
  });

  it("con un token vigente lo usa sin refrescar", async () => {
    const { state, handler } = createRefreshServer();
    vi.stubGlobal("fetch", handler);
    const session = await loadTab();
    const token = fakeJwt(10 * 60_000);
    session.setAccessToken(token);

    expect(await session.getRealtimeToken()).toBe(token);
    expect(state.refreshCalls).toBe(0);
  });

  it("con un token caducado usa el refresh compartido: varias llamadas, un solo refresh", async () => {
    const { state, handler } = createRefreshServer();
    vi.stubGlobal("fetch", handler);
    const session = await loadTab();
    session.setAccessToken(fakeJwt(-60_000));

    const [a, b, c] = await Promise.all([session.getRealtimeToken(), session.getRealtimeToken(), session.refreshSession()]);

    expect(state.refreshCalls).toBe(1);
    expect(state.revoked).toBe(false);
    expect(a).toBe("token-1");
    expect(b).toBe("token-1");
    expect(c.accessToken).toBe("token-1");
  });

  it("sin token también refresca, y un 401 da la sesión por perdida", async () => {
    const { state, handler } = createRefreshServer();
    state.revoked = true;
    vi.stubGlobal("fetch", handler);
    const session = await loadTab();
    const lost = vi.fn();
    session.onSessionLost(lost);

    await expect(session.getRealtimeToken()).rejects.toMatchObject({ status: 401 });
    expect(lost).toHaveBeenCalledTimes(1);
  });
});

describe("conexión SignalR", () => {
  afterEach(() => vi.doUnmock("@microsoft/signalr"));

  it("el accessTokenFactory es el token compartido de session.ts y la reconexión no se rinde", async () => {
    vi.resetModules();
    const captured: { url?: string; options?: { accessTokenFactory?: unknown } } = {};
    const builder = {
      withUrl: (url: string, options: { accessTokenFactory?: unknown }) => { captured.url = url; captured.options = options; return builder; },
      withAutomaticReconnect: vi.fn((policy: unknown) => { void policy; return builder; }),
      configureLogging: () => builder,
      build: () => ({}),
    };
    vi.doMock("@microsoft/signalr", () => ({ HubConnectionBuilder: function () { return builder; }, LogLevel: { Warning: 3 } }));

    const hub = await import("./hub");
    const session = await import("../api/session");
    hub.createHubConnection();

    expect(captured.url).toBe("/hubs/chat");
    expect(captured.options?.accessTokenFactory).toBe(session.getRealtimeToken);
    const policy = builder.withAutomaticReconnect.mock.calls[0]![0] as typeof hub.retryPolicy;
    // Nunca devuelve null (que significaría dejar de reintentar), ni siquiera tras muchos intentos.
    for (const previousRetryCount of [0, 3, 50]) {
      const delay = policy.nextRetryDelayInMilliseconds({ previousRetryCount, elapsedMilliseconds: 0, retryReason: new Error("x") });
      expect(delay).toBeGreaterThan(0);
      expect(delay).toBeLessThanOrEqual(30_500);
    }
  });
});
