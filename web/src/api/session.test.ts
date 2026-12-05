import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createRefreshServer, installFakeLocks, removeLocks } from "../testing/fakeApi";

async function loadTab() {
  vi.resetModules();
  return import("./session");
}

describe("refresh de sesión", () => {
  beforeEach(() => {
    removeLocks();
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    removeLocks();
  });

  it("comparte una única petición entre llamadas simultáneas en la pestaña (single-flight)", async () => {
    const { state, handler } = createRefreshServer();
    vi.stubGlobal("fetch", handler);
    const session = await loadTab();

    const results = await Promise.all([session.refreshSession(), session.refreshSession(), session.refreshSession()]);

    expect(state.refreshCalls).toBe(1);
    expect(state.revoked).toBe(false);
    expect(new Set(results.map((r) => r.accessToken)).size).toBe(1);
    expect(session.getAccessToken()).toBe("token-1");
  });

  it("permite un nuevo refresh cuando el anterior terminó", async () => {
    const { state, handler } = createRefreshServer();
    vi.stubGlobal("fetch", handler);
    const session = await loadTab();

    await session.refreshSession();
    await session.refreshSession();

    expect(state.refreshCalls).toBe(2);
    expect(state.revoked).toBe(false);
  });

  it("libera el single-flight tras un fallo", async () => {
    const { state, handler } = createRefreshServer();
    state.revoked = true;
    vi.stubGlobal("fetch", handler);
    const session = await loadTab();

    await expect(session.refreshSession()).rejects.toMatchObject({ status: 401 });
    await expect(session.refreshSession()).rejects.toMatchObject({ status: 401 });
    expect(state.refreshCalls).toBe(2);
  });

  it("un refresh colgado se aborta tras el timeout, no cierra la sesión y libera el lock", async () => {
    vi.useFakeTimers();
    try {
      const hung = vi.fn((_input: RequestInfo | URL, init?: RequestInit) =>
        new Promise<Response>((_resolve, reject) => {
          init?.signal?.addEventListener("abort", () => reject(new DOMException("Aborted", "AbortError")));
        }));
      vi.stubGlobal("fetch", hung);
      const locks = installFakeLocks();
      const session = await loadTab();
      const lost = vi.fn();
      session.onSessionLost(lost);

      const first = session.refreshSession();
      const assertion = expect(first).rejects.toMatchObject({ status: 0, message: "No se pudo conectar con el servidor." });
      await vi.advanceTimersByTimeAsync(session.REFRESH_TIMEOUT_MS);
      await assertion;
      expect(lost).not.toHaveBeenCalled();

      // El lock quedó libre: un nuevo intento llega a fetch.
      const { handler } = createRefreshServer();
      vi.stubGlobal("fetch", handler);
      const second = session.refreshSession();
      await vi.advanceTimersByTimeAsync(20);
      await expect(second).resolves.toMatchObject({ accessToken: "token-1" });
      expect(locks).toHaveBeenCalledTimes(2);
    } finally {
      vi.useRealTimers();
    }
  });

  it("envía la cookie de refresh con credentials: include", async () => {
    const { handler } = createRefreshServer();
    vi.stubGlobal("fetch", handler);
    const session = await loadTab();

    await session.refreshSession();

    expect(handler).toHaveBeenCalledWith("/api/auth/refresh", expect.objectContaining({ method: "POST", credentials: "include" }));
  });

  it("serializa con Web Locks los refresh de pestañas distintas", async () => {
    const { state, handler } = createRefreshServer();
    vi.stubGlobal("fetch", handler);
    const locks = installFakeLocks();
    const tabA = await loadTab();
    const tabB = await loadTab();

    await Promise.all([tabA.refreshSession(), tabB.refreshSession()]);

    expect(locks).toHaveBeenCalledTimes(2);
    expect(locks).toHaveBeenCalledWith("nexora-refresh", expect.any(Function));
    expect(state.refreshCalls).toBe(2);
    expect(state.revoked).toBe(false);
    expect(tabA.getAccessToken()).toBe("token-1");
    expect(tabB.getAccessToken()).toBe("token-2");
  });

  it("sin Web Locks degrada a single-flight dentro de la pestaña", async () => {
    const { state, handler } = createRefreshServer();
    vi.stubGlobal("fetch", handler);
    const session = await loadTab();
    expect("locks" in navigator).toBe(false);

    await Promise.all([session.refreshSession(), session.refreshSession()]);

    expect(state.refreshCalls).toBe(1);
    expect(state.revoked).toBe(false);
  });

  it("restoreSession devuelve el usuario o null sin lanzar", async () => {
    const ok = createRefreshServer();
    vi.stubGlobal("fetch", ok.handler);
    const session = await loadTab();
    expect(await session.restoreSession()).toMatchObject({ id: "u1" });

    const failing = createRefreshServer();
    failing.state.revoked = true;
    vi.stubGlobal("fetch", failing.handler);
    const other = await loadTab();
    expect(await other.restoreSession()).toBeNull();
  });

  it("no guarda el token en localStorage ni sessionStorage", async () => {
    const { handler } = createRefreshServer();
    vi.stubGlobal("fetch", handler);
    const session = await loadTab();

    await session.refreshSession();

    expect(session.getAccessToken()).not.toBeNull();
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
  });
});
