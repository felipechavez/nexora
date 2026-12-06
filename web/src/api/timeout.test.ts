import { afterEach, describe, expect, it, vi } from "vitest";
import { request } from "./http";

describe("timeout de las peticiones", () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it("una petición que no responde acaba como fallo de red (status 0), no se queda colgada", async () => {
    vi.useFakeTimers();
    vi.stubGlobal("fetch", (_url: string, init: RequestInit) =>
      new Promise((_resolve, reject) => init.signal?.addEventListener("abort", () => reject(new DOMException("abort", "AbortError")))));
    const result = request("/api/colgada", { timeoutMs: 5000 }).catch((e: unknown) => e);
    await vi.advanceTimersByTimeAsync(5001);
    expect(await result).toMatchObject({ status: 0, message: "No se pudo conectar con el servidor." });
  });

  it("una respuesta a tiempo no se corta", async () => {
    vi.stubGlobal("fetch", async () => new Response(JSON.stringify({ ok: true }), { status: 200 }));
    await expect(request("/api/ok")).resolves.toEqual({ ok: true });
  });
});
