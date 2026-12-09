import { vi } from "vitest";

/** Respuesta JSON de prueba. */
export function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

export const delay = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

/**
 * Servidor de refresh simulado que imita la regla de la API: dos refresh simultáneos con la misma
 * cookie son una reutilización y revocan la sesión entera.
 */
export function createRefreshServer() {
  const state = { refreshCalls: 0, inFlight: 0, revoked: false, rotations: 0, user: { id: "u1", displayName: "Ana", email: "ana@example.com", avatarId: null as string | null } };

  const handler = vi.fn(async (input: RequestInfo | URL): Promise<Response> => {
    if (String(input) !== "/api/auth/refresh") throw new Error(`Petición inesperada: ${String(input)}`);
    state.refreshCalls++;
    state.inFlight++;
    if (state.inFlight > 1) state.revoked = true;
    await delay(10);
    state.inFlight--;
    if (state.revoked) return json({ title: "Sesión no válida", status: 401 }, 401);
    state.rotations++;
    const issued = `token-${state.rotations}`;
    return json({ accessToken: issued, expiresIn: 900, user: state.user });
  });

  return { state, handler };
}

/** Simula navigator.locks: una cola compartida por todas las «pestañas» del test. */
export function installFakeLocks() {
  let tail: Promise<unknown> = Promise.resolve();
  const request = vi.fn(<T>(_name: string, callback: () => Promise<T>): Promise<T> => {
    const run = tail.then(callback);
    tail = run.catch(() => undefined);
    return run;
  });
  Object.defineProperty(navigator, "locks", { value: { request }, configurable: true });
  return request;
}

export function removeLocks() {
  Reflect.deleteProperty(navigator, "locks");
}
