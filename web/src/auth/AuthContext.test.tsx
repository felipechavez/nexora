import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { StrictMode, useState } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { getAccessToken, resetSessionForTests } from "../api/session";
import { createRefreshServer, json, removeLocks } from "../testing/fakeApi";
import { AuthProvider, useAuth } from "./AuthContext";

function Probe() {
  const { status, user } = useAuth();
  return <p>{status}:{user?.displayName ?? "-"}</p>;
}

describe("AuthProvider", () => {
  beforeEach(() => {
    resetSessionForTests();
    removeLocks();
  });
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it("restaura la sesión con un único refresh aunque StrictMode duplique el efecto", async () => {
    const { state, handler } = createRefreshServer();
    vi.stubGlobal("fetch", handler);

    render(<StrictMode><AuthProvider><Probe /></AuthProvider></StrictMode>);

    await waitFor(() => expect(screen.getByText("authenticated:Ana")).toBeTruthy());
    expect(state.refreshCalls).toBe(1);
    expect(state.revoked).toBe(false);
  });

  function LogoutProbe() {
    const { status, logout } = useAuth();
    const [error, setError] = useState("");
    return (
      <>
        <p>{status}</p>
        <button type="button" onClick={() => { logout().catch((e: Error) => setError(e.message)); }}>Salir</button>
        <p>{error}</p>
      </>
    );
  }

  /** Refresh correcto y logout con la respuesta que se indique (una función que lanza simula la red caída). */
  function serverWithLogout(logout: () => Response) {
    const { handler } = createRefreshServer();
    return vi.fn(async (input: RequestInfo | URL) =>
      String(input) === "/api/auth/logout" ? logout() : handler(input));
  }

  it("si el logout falla por red mantiene la sesión y avisa en español", async () => {
    vi.stubGlobal("fetch", serverWithLogout(() => { throw new TypeError("Failed to fetch"); }));
    render(<AuthProvider><LogoutProbe /></AuthProvider>);
    await waitFor(() => expect(screen.getByText("authenticated")).toBeTruthy());

    fireEvent.click(screen.getByText("Salir"));

    await waitFor(() => expect(screen.getByText("No se pudo conectar con el servidor.")).toBeTruthy());
    expect(screen.getByText("authenticated")).toBeTruthy();
    expect(getAccessToken()).not.toBeNull();
  });

  it("si el logout devuelve 5xx mantiene la sesión", async () => {
    vi.stubGlobal("fetch", serverWithLogout(() => json({ title: "Error" }, 503)));
    render(<AuthProvider><LogoutProbe /></AuthProvider>);
    await waitFor(() => expect(screen.getByText("authenticated")).toBeTruthy());

    fireEvent.click(screen.getByText("Salir"));

    await waitFor(() => expect(screen.getByText("Error del servidor. Inténtalo más tarde.")).toBeTruthy());
    expect(screen.getByText("authenticated")).toBeTruthy();
  });

  it.each([204, 401])("si el logout responde %i limpia la sesión", async (status) => {
    vi.stubGlobal("fetch", serverWithLogout(() => (status === 204 ? new Response(null, { status }) : json({ title: "No autorizado" }, status))));
    render(<AuthProvider><LogoutProbe /></AuthProvider>);
    await waitFor(() => expect(screen.getByText("authenticated")).toBeTruthy());

    fireEvent.click(screen.getByText("Salir"));

    await waitFor(() => expect(screen.getByText("anonymous")).toBeTruthy());
    expect(getAccessToken()).toBeNull();
  });

  it("queda anónimo si no hay sesión que restaurar", async () => {
    const { state, handler } = createRefreshServer();
    state.revoked = true;
    vi.stubGlobal("fetch", handler);

    render(<StrictMode><AuthProvider><Probe /></AuthProvider></StrictMode>);

    await waitFor(() => expect(screen.getByText("anonymous:-")).toBeTruthy());
    expect(state.refreshCalls).toBe(1);
  });
});
