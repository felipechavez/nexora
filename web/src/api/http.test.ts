import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { json } from "../testing/fakeApi";
import { accountApi, authApi } from "./client";
import { ApiError } from "./errors";
import { request } from "./http";
import { getAccessToken, onSessionLost, resetSessionForTests, setAccessToken } from "./session";

interface Call { url: string; auth: string | null }

/** API simulada: /api/ping exige el token «new»; /api/auth/refresh entrega «new» salvo que falle. */
function fakeApi(options: { refreshStatus?: number; pingAlways401?: boolean } = {}) {
  const calls: Call[] = [];
  const fn = vi.fn(async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const url = String(input);
    const auth = new Headers(init?.headers).get("Authorization");
    calls.push({ url, auth });
    if (url === "/api/auth/refresh") {
      await new Promise((r) => setTimeout(r, 5));
      if (options.refreshStatus && options.refreshStatus !== 200) return json({ title: "Sesión no válida" }, options.refreshStatus);
      return json({ accessToken: "new", expiresIn: 900, user: { id: "u1", displayName: "Ana", email: "ana@example.com" } });
    }
    if (url === "/api/ping") {
      return !options.pingAlways401 && auth === "Bearer new" ? json({ ok: true }) : json({ title: "No autorizado" }, 401);
    }
    throw new Error(`Petición inesperada: ${url}`);
  });
  return { calls, fn, count: (url: string) => calls.filter((c) => c.url === url).length };
}

describe("cliente de API", () => {
  beforeEach(() => {
    resetSessionForTests();
  });
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("envía el access token en la cabecera Authorization", async () => {
    const api = fakeApi();
    vi.stubGlobal("fetch", api.fn);
    setAccessToken("new");

    await expect(request("/api/ping")).resolves.toEqual({ ok: true });
    expect(api.count("/api/auth/refresh")).toBe(0);
  });

  it("ante un 401 refresca una vez y reintenta", async () => {
    const api = fakeApi();
    vi.stubGlobal("fetch", api.fn);
    setAccessToken("old");

    await expect(request("/api/ping")).resolves.toEqual({ ok: true });

    expect(api.count("/api/auth/refresh")).toBe(1);
    expect(api.count("/api/ping")).toBe(2);
    expect(getAccessToken()).toBe("new");
  });

  it("varias peticiones con 401 simultáneas provocan un único refresh", async () => {
    const api = fakeApi();
    vi.stubGlobal("fetch", api.fn);
    setAccessToken("old");

    await Promise.all([request("/api/ping"), request("/api/ping"), request("/api/ping")]);

    expect(api.count("/api/auth/refresh")).toBe(1);
  });

  it("si el reintento vuelve a dar 401 cierra la sesión sin refrescar de nuevo", async () => {
    const api = fakeApi({ pingAlways401: true });
    vi.stubGlobal("fetch", api.fn);
    const lost = vi.fn();
    onSessionLost(lost);
    setAccessToken("old");

    await expect(request("/api/ping")).rejects.toMatchObject({ status: 401 });

    expect(api.count("/api/auth/refresh")).toBe(1);
    expect(lost).toHaveBeenCalledTimes(1);
    expect(getAccessToken()).toBeNull();
  });

  it("si el refresh falla con 401 cierra la sesión", async () => {
    const api = fakeApi({ refreshStatus: 401 });
    vi.stubGlobal("fetch", api.fn);
    const lost = vi.fn();
    onSessionLost(lost);
    setAccessToken("old");

    await expect(request("/api/ping")).rejects.toBeInstanceOf(ApiError);

    expect(api.count("/api/ping")).toBe(1);
    expect(lost).toHaveBeenCalledTimes(1);
  });

  it("un fallo del servidor en el refresh no cierra la sesión", async () => {
    const api = fakeApi({ refreshStatus: 503 });
    vi.stubGlobal("fetch", api.fn);
    const lost = vi.fn();
    onSessionLost(lost);
    setAccessToken("old");

    await expect(request("/api/ping")).rejects.toMatchObject({ status: 503 });
    expect(lost).not.toHaveBeenCalled();
  });

  it("mapea ProblemDetails con errores de validación por campo", async () => {
    vi.stubGlobal("fetch", vi.fn(async () =>
      json({ title: "One or more validation errors occurred.", status: 400, errors: { Name: ["Debe tener entre 1 y 100 caracteres."] } }, 400)));
    setAccessToken("new");

    const error = await request("/api/servers", { method: "POST", body: { name: "" } }).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    const apiError = error as ApiError;
    expect(apiError.status).toBe(400);
    expect(apiError.field("name")).toBe("Debe tener entre 1 y 100 caracteres.");
    expect(apiError.hasFieldErrors).toBe(true);
  });

  it("usa el detalle del ProblemDetails como mensaje y un texto por defecto sin cuerpo", async () => {
    const fn = vi.fn()
      .mockResolvedValueOnce(json({ title: "Prohibido", detail: "No tienes permiso para realizar esta acción." }, 403))
      .mockResolvedValueOnce(new Response("<html>", { status: 502 }));
    vi.stubGlobal("fetch", fn);
    setAccessToken("new");

    await expect(request("/api/x")).rejects.toThrow("No tienes permiso para realizar esta acción.");
    await expect(request("/api/x")).rejects.toThrow("Error del servidor. Inténtalo más tarde.");
  });

  it("un fetch rechazado se convierte en un ApiError en español", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => { throw new TypeError("Failed to fetch"); }));
    setAccessToken("new");

    const error = await request("/api/x").catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).message).toBe("No se pudo conectar con el servidor.");
  });

  it("un fallo de red en el refresh no cierra la sesión", async () => {
    const fn = vi.fn(async (input: RequestInfo | URL) => {
      if (String(input) === "/api/auth/refresh") throw new TypeError("Failed to fetch");
      return json({ title: "No autorizado" }, 401);
    });
    vi.stubGlobal("fetch", fn);
    const lost = vi.fn();
    onSessionLost(lost);
    setAccessToken("old");

    await expect(request("/api/ping")).rejects.toThrow("No se pudo conectar con el servidor.");
    expect(lost).not.toHaveBeenCalled();
  });

  it("devuelve undefined en un 204", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => new Response(null, { status: 204 })));
    setAccessToken("new");
    await expect(request("/api/x", { method: "DELETE" })).resolves.toBeUndefined();
  });

  it("el login guarda el token solo en memoria y envía cookies", async () => {
    const fn = vi.fn(async () => json({ accessToken: "abc", expiresIn: 900, user: { id: "u1", displayName: "Ana", email: "ana@example.com" } }));
    vi.stubGlobal("fetch", fn);

    await authApi.login("ana@example.com", "una-clave-larga-de-prueba");

    expect(getAccessToken()).toBe("abc");
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
    expect(fn).toHaveBeenCalledWith("/api/auth/login", expect.objectContaining({ credentials: "include" }));
  });

  it("un Blob se envía tal cual y con su propio Content-Type (sin JSON.stringify)", async () => {
    const fn = vi.fn<typeof fetch>(async () => json({ id: "u1", displayName: "Ana", email: "ana@example.com", avatarId: "a1" }));
    vi.stubGlobal("fetch", fn);
    setAccessToken("new");
    const image = new Blob([new Uint8Array([1, 2, 3])], { type: "image/webp" });

    await accountApi.uploadAvatar(image);

    const init = fn.mock.calls[0]?.[1];
    expect(init?.method).toBe("PUT");
    expect(init?.body).toBe(image);
    expect(new Headers(init?.headers).get("Content-Type")).toBe("image/webp");
  });

  it("un cuerpo JSON sigue enviándose como application/json", async () => {
    const fn = vi.fn<typeof fetch>(async () => json({ ok: true }));
    vi.stubGlobal("fetch", fn);
    setAccessToken("new");

    await request("/api/x", { method: "POST", body: { a: 1 } });

    const init = fn.mock.calls[0]?.[1];
    expect(init?.body).toBe('{"a":1}');
    expect(new Headers(init?.headers).get("Content-Type")).toBe("application/json");
  });

  it("ApiError.extensions conserva el resto del ProblemDetails (servers del 409)", async () => {
    const servers = [{ id: "s1", name: "Servidor ficticio" }];
    vi.stubGlobal("fetch", vi.fn(async () => json({ title: "Conflicto", status: 409, detail: "Eres propietario.", servers }, 409)));
    setAccessToken("new");

    const error = await accountApi.deleteAccount("clave-ficticia-1", "ELIMINAR").catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    const apiError = error as ApiError;
    expect(apiError.status).toBe(409);
    expect(apiError.extensions.servers).toEqual(servers);
    expect(apiError.extensions).not.toHaveProperty("title");
    // Un 409 no es una sesión caducada: el token se conserva.
    expect(getAccessToken()).toBe("new");
  });

  it("changePassword guarda el access token nuevo (como el login) y envía cookies", async () => {
    const fn = vi.fn<typeof fetch>(async () =>
      json({ accessToken: "nuevo", expiresIn: 900, user: { id: "u1", displayName: "Ana", email: "ana@example.com", avatarId: null } }));
    vi.stubGlobal("fetch", fn);
    setAccessToken("viejo");

    const auth = await accountApi.changePassword("clave-actual-ficticia", "clave-nueva-ficticia");

    expect(auth.user.id).toBe("u1");
    expect(getAccessToken()).toBe("nuevo");
    expect(fn).toHaveBeenCalledWith("/api/auth/password", expect.objectContaining({ method: "POST", credentials: "include" }));
  });

  it("logoutAll y deleteAccount borran el token en memoria al terminar", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => new Response(null, { status: 204 })));
    setAccessToken("new");
    await accountApi.logoutAll();
    expect(getAccessToken()).toBeNull();

    setAccessToken("new");
    await accountApi.deleteAccount("clave-ficticia-1", "ELIMINAR");
    expect(getAccessToken()).toBeNull();
  });
});
