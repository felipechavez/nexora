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
      build: () => ({ onreconnected: vi.fn() }),
    };
    vi.doMock("@microsoft/signalr", () => ({
      HubConnectionBuilder: function () { return builder; }, LogLevel: { Warning: 3 },
      HttpClient: class {}, DefaultHttpClient: class {}, NullLogger: { instance: {} },
    }));

    const hub = await import("./hub");
    const session = await import("../api/session");
    hub.createHubConnection();

    expect(captured.url).toBe("/hubs/chat");
    expect(captured.options?.accessTokenFactory).toBe(session.getRealtimeToken);
    const policy = builder.withAutomaticReconnect.mock.calls[0]![0] as ReturnType<typeof hub.createRetryPolicy>;
    // Nunca devuelve null (que significaría dejar de reintentar), ni siquiera tras muchos intentos.
    for (const previousRetryCount of [0, 3, 50]) {
      const delay = policy.nextRetryDelayInMilliseconds({ previousRetryCount, elapsedMilliseconds: 0, retryReason: new Error("x") });
      expect(delay).toBeGreaterThan(0);
      expect(delay).toBeLessThanOrEqual(30_500);
    }
  });

  describe("401 durante la reconexión automática", () => {
    // Tal como lo entrega SignalR: el HttpError se envuelve y pierde el statusCode; el 401 solo lo sabe el cliente HTTP.
    const unauthorized = new Error("Failed to complete negotiation with the server: Error: Unauthorized: Status code '401'");
    let negotiated401 = false;
    const consume = () => { const value = negotiated401; negotiated401 = false; return value; };
    const reject401 = () => { negotiated401 = true; return unauthorized; };
    const context = (retryReason: Error, previousRetryCount = 0) => ({ previousRetryCount, elapsedMilliseconds: 0, retryReason });

    /** Simula el ciclo real de SignalR: política -> accessTokenFactory (negociación) con el servidor que decide. */
    async function setup(refreshResponse: () => Response) {
      vi.resetModules();
      const session = await import("../api/session");
      const hub = await import("./hub");
      const fetchMock = vi.fn(async () => refreshResponse());
      vi.stubGlobal("fetch", fetchMock);
      session.setAccessToken("token-viejo");
      return { session, hub, fetchMock };
    }
    const ok = () => new Response(JSON.stringify({ accessToken: "nuevo", expiresIn: 900, user: {} }), { status: 200 });
    afterEach(() => vi.unstubAllGlobals());

    it("un 401 marca el token como obsoleto: la siguiente negociación refresca aunque no haya caducado", async () => {
      const { session, hub, fetchMock } = await setup(ok);
      const policy = hub.createRetryPolicy(consume);
      // El token en memoria (con el stamp viejo) sigue sin caducar: sin la marca se reutilizaría en bucle.
      expect(await session.getRealtimeToken()).toBe("token-viejo");

      expect(policy.nextRetryDelayInMilliseconds(context(reject401()))).toBe(0);
      expect(await session.getRealtimeToken()).toBe("nuevo");
      expect(fetchMock).toHaveBeenCalledTimes(1);
      expect(await session.getRealtimeToken()).toBe("nuevo");
      expect(fetchMock).toHaveBeenCalledTimes(1); // no vuelve a refrescar: la marca se limpió
    });

    it("si tras refrescar vuelve a dar 401, cierra la sesión y detiene la reconexión (null)", async () => {
      const { session, hub } = await setup(ok);
      const lost = vi.fn();
      session.onSessionLost(lost);
      const policy = hub.createRetryPolicy(consume);

      policy.nextRetryDelayInMilliseconds(context(reject401()));
      await session.getRealtimeToken();
      expect(policy.nextRetryDelayInMilliseconds(context(reject401(), 1))).toBeNull();
      expect(lost).toHaveBeenCalledTimes(1);
    });

    it("si el refresh es rechazado con 401, la sesión se da por perdida", async () => {
      const { session, hub } = await setup(() => new Response(JSON.stringify({ title: "x" }), { status: 401 }));
      const lost = vi.fn();
      session.onSessionLost(lost);
      hub.createRetryPolicy(consume).nextRetryDelayInMilliseconds(context(reject401()));
      await expect(session.getRealtimeToken()).rejects.toMatchObject({ status: 401 });
      expect(lost).toHaveBeenCalledTimes(1);
    });

    it("un fallo de red en el refresh no cierra la sesión y se vuelve a refrescar en el intento siguiente", async () => {
      let fail = true;
      const { session, hub, fetchMock } = await setup(() => {
        if (fail) throw new TypeError("Failed to fetch");
        return ok();
      });
      const lost = vi.fn();
      session.onSessionLost(lost);
      const policy = hub.createRetryPolicy(consume);

      policy.nextRetryDelayInMilliseconds(context(reject401()));
      await expect(session.getRealtimeToken()).rejects.toMatchObject({ status: 0 });
      expect(lost).not.toHaveBeenCalled();
      // El fallo de red no es un 401: sigue el backoff normal.
      expect(policy.nextRetryDelayInMilliseconds(context(new Error("red"), 1))).toBeGreaterThan(0);

      fail = false;
      expect(await session.getRealtimeToken()).toBe("nuevo");
      expect(fetchMock).toHaveBeenCalledTimes(2);
    });

    it("onConnected reinicia el contador: un cambio de stamp posterior vuelve a refrescar", async () => {
      const { session, hub } = await setup(ok);
      const policy = hub.createRetryPolicy(consume);
      policy.nextRetryDelayInMilliseconds(context(reject401()));
      await session.getRealtimeToken();
      policy.onConnected();
      expect(policy.nextRetryDelayInMilliseconds(context(reject401()))).toBe(0);
    });
  });
});
