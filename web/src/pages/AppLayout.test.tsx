import { cleanup, render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AppLayout } from "./AppLayout";

const updateUser = vi.fn();
const handlers = new Map<string, (payload: never) => void>();
const user = { id: "u1", displayName: "Usuario Ficticio", email: "usuario@example.com", avatarId: null };

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ status: "authenticated", user, logout: vi.fn(), updateUser }),
}));
vi.mock("../api/client", () => ({ serversApi: { list: vi.fn(async () => []), create: vi.fn() } }));
vi.mock("../realtime/RealtimeContext", () => ({
  RealtimeProvider: ({ children }: { children: ReactNode }) => <>{children}</>,
  useRealtime: () => ({ status: "connected", ready: true, client: null }),
  useRealtimeEvent: (name: string, handler: (payload: never) => void) => { handlers.set(name, handler); },
}));
vi.mock("../chat/UnreadContext", () => ({
  UnreadProvider: ({ children }: { children: ReactNode }) => <>{children}</>,
  useUnread: () => ({ unread: {} }),
}));
vi.mock("../voice/VoiceContext", () => ({ VoiceProvider: ({ children }: { children: ReactNode }) => <>{children}</> }));
vi.mock("../voice/VoiceDock", () => ({ VoiceDockProvider: ({ children }: { children: ReactNode }) => <>{children}</> }));
vi.mock("../voice/VoicePanel", () => ({ VoicePanel: () => null }));
vi.mock("../desktop/UpdateNotice", () => ({ UpdateNotice: () => null }));

beforeEach(() => {
  updateUser.mockReset();
  handlers.clear();
});
afterEach(cleanup);

function renderLayout() {
  return render(
    <MemoryRouter initialEntries={["/"]}>
      <Routes>
        <Route element={<AppLayout />}>
          <Route index element={<p>Inicio</p>} />
          <Route path="/settings/account" element={<p>Cuenta</p>} />
        </Route>
      </Routes>
    </MemoryRouter>,
  );
}

describe("AppLayout (rail del usuario)", () => {
  it("el avatar es un enlace a /settings con nombre accesible «Configuración de usuario»", async () => {
    renderLayout();
    const link = await screen.findByRole("link", { name: "Configuración de usuario" });
    expect(link.getAttribute("href")).toBe("/settings");
    expect(link.getAttribute("title")).toBe("Configuración de usuario");
    expect(screen.queryByRole("link", { name: /Ajustes/ })).toBeNull();
  });

  it("conserva el texto «Sesión de …» dentro de .rail-user y el botón «Salir»", async () => {
    const { container } = renderLayout();
    await screen.findByRole("button", { name: "Salir" });
    expect(container.querySelector(".rail-user")?.textContent).toContain("Sesión de Usuario Ficticio");
  });

  it("un UserUpdated propio llama a updateUser con nombre y avatar (sin correo)", async () => {
    renderLayout();
    await screen.findByRole("button", { name: "Salir" });
    handlers.get("UserUpdated")?.({ userId: "u1", displayName: "Nombre Nuevo", avatarId: "a1" } as never);
    expect(updateUser).toHaveBeenCalledWith({ displayName: "Nombre Nuevo", avatarId: "a1" });
  });

  it("un UserUpdated de otro usuario no toca al propio", async () => {
    renderLayout();
    await screen.findByRole("button", { name: "Salir" });
    handlers.get("UserUpdated")?.({ userId: "u2", displayName: "Otra Persona", avatarId: null } as never);
    expect(updateUser).not.toHaveBeenCalled();
  });
});
