import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { useEffect, useState, type ReactNode } from "react";
import { MemoryRouter, Navigate, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AccountSection } from "../account/AccountSection";
import { DangerZoneSection } from "../account/DangerZoneSection";
import { NotificationsSection } from "../account/NotificationsSection";
import { SessionsSection } from "../account/SessionsSection";
import { VoiceSection } from "../account/VoiceSection";
import { accountApi } from "../api/client";
import { ApiError } from "../api/errors";
import type { Server } from "../api/types";
import { ServersContext } from "./ServersContext";
import { UserSettingsPage } from "./UserSettingsPage";

const flags = { desktop: false };
const updateUser = vi.fn();
const logoutAll = vi.fn(async () => undefined);
const deleteAccount = vi.fn<(password: string, confirmation: string) => Promise<void>>(async () => undefined);
const setDevice = vi.fn();
const requestNotifications = vi.fn();
const voice: { session: unknown } = { session: null };
const unread = { notificationPermission: "default" as string };
const auth = { user: { id: "u1", displayName: "Usuario Ficticio", email: "usuario@example.com", avatarId: null as string | null } };

vi.mock("../desktop", () => ({ isDesktop: () => flags.desktop }));
vi.mock("../desktop/DesktopSection", () => ({ DesktopSection: () => <div data-testid="desktop-settings" /> }));
vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ user: auth.user, updateUser, logoutAll, deleteAccount }),
}));
vi.mock("../voice/VoiceContext", () => ({ useVoice: () => ({ session: voice.session, setDevice }) }));
vi.mock("../chat/UnreadContext", () => ({ useUnread: () => ({ notificationPermission: unread.notificationPermission, requestNotifications }) }));
vi.mock("livekit-client", () => ({
  Room: {
    getLocalDevices: vi.fn(async (kind: string) =>
      kind === "audioinput"
        ? [{ deviceId: "mic1", label: "Micrófono ficticio" }, { deviceId: "mic2", label: "Micrófono dos" }]
        : [{ deviceId: "spk1", label: "Altavoz ficticio" }]),
  },
}));
vi.mock("../api/client", () => ({
  accountApi: {
    updateProfile: vi.fn(), changeEmail: vi.fn(), changePassword: vi.fn(), uploadAvatar: vi.fn(), removeAvatar: vi.fn(),
  },
}));

const server = (id: string, name: string, role: Server["role"]): Server => ({ id, name, role, createdAt: "2026-01-01T00:00:00Z" });
const refresh = vi.fn();

let setLive: (servers: Server[]) => void = () => undefined;

function Servers({ initial, children }: { initial: Server[]; children: ReactNode }) {
  const [servers, set] = useState(initial);
  useEffect(() => {
    setLive = set;
  }, [set]);
  return <ServersContext value={{ servers, refresh, upsert: vi.fn(), remove: vi.fn() }}>{children}</ServersContext>;
}

function renderAt(path: string, servers: Server[] = []) {
  return render(
    <Servers initial={servers}>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/login" element={<p>Login</p>} />
          <Route path="/settings" element={<UserSettingsPage />}>
            <Route index element={<Navigate to="account" replace />} />
            <Route path="account" element={<AccountSection />} />
            <Route path="voice" element={<VoiceSection />} />
            {flags.desktop && <Route path="desktop" element={<div data-testid="desktop-settings" />} />}
            <Route path="notifications" element={<NotificationsSection />} />
            <Route path="sessions" element={<SessionsSection />} />
            <Route path="danger" element={<DangerZoneSection />} />
          </Route>
        </Routes>
      </MemoryRouter>
    </Servers>,
  );
}

beforeEach(() => {
  flags.desktop = false;
  voice.session = null;
  unread.notificationPermission = "default";
  auth.user = { id: "u1", displayName: "Usuario Ficticio", email: "usuario@example.com", avatarId: null };
  for (const fn of [updateUser, logoutAll, deleteAccount, setDevice, requestNotifications, refresh]) fn.mockClear();
  for (const fn of Object.values(accountApi)) (fn as ReturnType<typeof vi.fn>).mockReset();
  localStorage.clear();
});
afterEach(cleanup);

describe("menú de la configuración de usuario", () => {
  it("/settings abre Mi cuenta y el menú marca la sección con aria-current", () => {
    renderAt("/settings");
    const nav = screen.getByRole("navigation", { name: "Secciones de configuración" });
    expect(screen.getByRole("heading", { level: 1, name: "Configuración de usuario" })).toBeTruthy();
    expect(within(nav).getByRole("link", { name: "Mi cuenta" }).getAttribute("aria-current")).toBe("page");
    expect(within(nav).getByRole("link", { name: "Voz y audio" }).getAttribute("aria-current")).toBeNull();
    expect(screen.getByRole("heading", { name: "Mi cuenta" })).toBeTruthy();
    expect(within(nav).queryByText(/Ajustes/)).toBeNull();
  });

  it("en el navegador no hay «Escritorio»; en escritorio sí, y su ruta muestra desktop-settings", () => {
    renderAt("/settings");
    expect(screen.queryByRole("link", { name: "Escritorio" })).toBeNull();
    cleanup();
    flags.desktop = true;
    renderAt("/settings/desktop");
    expect(screen.getByRole("link", { name: "Escritorio" }).getAttribute("aria-current")).toBe("page");
    expect(screen.getByTestId("desktop-settings")).toBeTruthy();
  });
});

describe("Mi cuenta", () => {
  it("guarda el nombre y aplica la respuesta completa al contexto", async () => {
    const updated = { ...auth.user, displayName: "Nombre Nuevo" };
    vi.mocked(accountApi.updateProfile).mockResolvedValue(updated);
    renderAt("/settings/account");

    fireEvent.change(screen.getByLabelText("Nombre visible"), { target: { value: "Nombre Nuevo" } });
    fireEvent.click(screen.getByRole("button", { name: "Guardar nombre" }));

    await waitFor(() => expect(updateUser).toHaveBeenCalledWith(updated));
    expect(accountApi.updateProfile).toHaveBeenCalledWith("Nombre Nuevo");
  });

  it("un error de campo se muestra en su campo", async () => {
    vi.mocked(accountApi.updateProfile).mockRejectedValue(new ApiError(400, "Error", "Inválido", { displayName: ["Nombre demasiado largo."] }));
    renderAt("/settings/account");
    fireEvent.click(screen.getByRole("button", { name: "Guardar nombre" }));
    expect(await screen.findByText("Nombre demasiado largo.")).toBeTruthy();
  });

  it("el correo ya usado (409) se muestra como mensaje general", async () => {
    vi.mocked(accountApi.changeEmail).mockRejectedValue(new ApiError(409, "Conflicto", "No se pudo usar ese correo."));
    renderAt("/settings/account");
    fireEvent.change(screen.getByLabelText("Confirma con tu contraseña"), { target: { value: "clave-ficticia-1" } });
    fireEvent.click(screen.getByRole("button", { name: "Guardar correo" }));
    expect((await screen.findByRole("alert")).textContent).toBe("No se pudo usar ese correo.");
  });

  it("una contraseña actual errónea (400) se muestra en el campo y no cierra la sesión", async () => {
    vi.mocked(accountApi.changePassword).mockRejectedValue(new ApiError(400, "Error", "x", { currentPassword: ["La contraseña actual no es correcta."] }));
    renderAt("/settings/account");
    fireEvent.change(screen.getByLabelText("Contraseña actual"), { target: { value: "mala" } });
    fireEvent.change(screen.getByLabelText("Contraseña nueva"), { target: { value: "clave-nueva-ficticia" } });
    fireEvent.change(screen.getByLabelText("Repite la contraseña nueva"), { target: { value: "clave-nueva-ficticia" } });
    fireEvent.click(screen.getByRole("button", { name: "Cambiar contraseña" }));
    expect(await screen.findByText("La contraseña actual no es correcta.")).toBeTruthy();
    expect(logoutAll).not.toHaveBeenCalled();
    expect(updateUser).not.toHaveBeenCalled();
  });

  it("una confirmación distinta no hace ninguna petición", () => {
    renderAt("/settings/account");
    fireEvent.change(screen.getByLabelText("Contraseña nueva"), { target: { value: "clave-nueva-ficticia" } });
    fireEvent.change(screen.getByLabelText("Repite la contraseña nueva"), { target: { value: "otra" } });
    fireEvent.click(screen.getByRole("button", { name: "Cambiar contraseña" }));
    expect(screen.getByText("Las contraseñas no coinciden.")).toBeTruthy();
    expect(accountApi.changePassword).not.toHaveBeenCalled();
  });

  it("un cambio de contraseña correcto actualiza el usuario y avisa", async () => {
    vi.mocked(accountApi.changePassword).mockResolvedValue({ accessToken: "t", expiresIn: 900, user: auth.user });
    renderAt("/settings/account");
    fireEvent.change(screen.getByLabelText("Contraseña actual"), { target: { value: "clave-actual-ficticia" } });
    fireEvent.change(screen.getByLabelText("Contraseña nueva"), { target: { value: "clave-nueva-ficticia" } });
    fireEvent.change(screen.getByLabelText("Repite la contraseña nueva"), { target: { value: "clave-nueva-ficticia" } });
    fireEvent.click(screen.getByRole("button", { name: "Cambiar contraseña" }));
    expect(await screen.findByText(/Contraseña cambiada/)).toBeTruthy();
    expect(updateUser).toHaveBeenCalledWith(auth.user);
  });

  it("«Quitar avatar» solo aparece con avatar y llama a la API", async () => {
    renderAt("/settings/account");
    expect(screen.queryByRole("button", { name: "Quitar avatar" })).toBeNull();
    cleanup();
    auth.user = { ...auth.user, avatarId: "a1" };
    const without = { ...auth.user, avatarId: null };
    vi.mocked(accountApi.removeAvatar).mockResolvedValue(without);
    renderAt("/settings/account");
    fireEvent.click(screen.getByRole("button", { name: "Quitar avatar" }));
    await waitFor(() => expect(updateUser).toHaveBeenCalledWith(without));
  });

  it("un archivo que no es imagen se rechaza en el cliente y no hace peticiones", async () => {
    renderAt("/settings/account");
    const input = screen.getByLabelText("Archivo de avatar");
    fireEvent.change(input, { target: { files: [new File(["x"], "nota.txt", { type: "text/plain" })] } });
    expect((await screen.findByRole("alert")).textContent).toMatch(/no es una imagen/);
    expect(accountApi.uploadAvatar).not.toHaveBeenCalled();
  });
});

describe("Voz y audio", () => {
  it("lista los dispositivos y guarda la elección con la clave del panel de voz", async () => {
    renderAt("/settings/voice");
    const mic = await screen.findByRole("option", { name: "Micrófono dos" });
    expect(mic).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Micrófono"), { target: { value: "mic2" } });
    expect(localStorage.getItem("nexora.voice.input")).toBe("mic2");
    expect(setDevice).not.toHaveBeenCalled();
  });

  it("con una llamada activa aplica el cambio con setDevice", async () => {
    voice.session = { status: "connected", inputId: "mic1", outputId: "" };
    renderAt("/settings/voice");
    await screen.findByRole("option", { name: "Micrófono dos" });
    expect((screen.getByLabelText("Micrófono") as HTMLSelectElement).value).toBe("mic1");
    fireEvent.change(screen.getByLabelText("Micrófono"), { target: { value: "mic2" } });
    expect(setDevice).toHaveBeenCalledWith("audioinput", "mic2");
  });
});

describe("Voz y audio sin permiso", () => {
  it("sin etiquetas ni deviceId ofrece pedir acceso y vuelve a enumerar con permiso", async () => {
    const { Room } = await import("livekit-client");
    const spy = vi.mocked(Room.getLocalDevices);
    spy.mockResolvedValueOnce([{ deviceId: "", label: "" } as MediaDeviceInfo]);
    renderAt("/settings/voice");
    fireEvent.click(await screen.findByRole("button", { name: "Permitir acceso al micrófono" }));
    await waitFor(() => expect(spy).toHaveBeenCalledWith("audioinput", true));
    expect(await screen.findByRole("option", { name: "Micrófono dos" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Permitir acceso al micrófono" })).toBeNull();
  });

  it("si se deniega el permiso lo explica", async () => {
    const { Room } = await import("livekit-client");
    const spy = vi.mocked(Room.getLocalDevices);
    spy.mockResolvedValueOnce([]).mockRejectedValueOnce(new Error("denegado"));
    renderAt("/settings/voice");
    fireEvent.click(await screen.findByRole("button", { name: "Permitir acceso al micrófono" }));
    expect((await screen.findByRole("alert")).textContent).toMatch(/No se pudo acceder al micrófono/);
  });

  it("con llamada activa muestra el aviso de error de setDevice", async () => {
    voice.session = { status: "connected", inputId: "mic1", outputId: "", notice: "No se pudo usar ese dispositivo. Se mantiene el anterior." };
    renderAt("/settings/voice");
    expect((await screen.findByRole("alert")).textContent).toMatch(/No se pudo usar ese dispositivo/);
  });
});

describe("Notificaciones", () => {
  it("con permiso por defecto ofrece el botón", () => {
    renderAt("/settings/notifications");
    fireEvent.click(screen.getByRole("button", { name: "Activar notificaciones" }));
    expect(requestNotifications).toHaveBeenCalledTimes(1);
  });

  it("con permiso concedido lo indica y no ofrece el botón", () => {
    unread.notificationPermission = "granted";
    renderAt("/settings/notifications");
    expect(screen.getByText(/están activadas/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Activar notificaciones" })).toBeNull();
  });

  it("con permiso denegado lo explica y no ofrece el botón", () => {
    unread.notificationPermission = "denied";
    renderAt("/settings/notifications");
    expect(screen.getByText(/Has bloqueado las notificaciones/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Activar notificaciones" })).toBeNull();
  });
});

describe("Sesiones", () => {
  it("pide confirmación antes de cerrar todas las sesiones", async () => {
    renderAt("/settings/sessions");
    fireEvent.click(screen.getByRole("button", { name: "Cerrar todas las sesiones" }));
    const dialog = await screen.findByRole("dialog");
    expect(logoutAll).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole("button", { name: "Cerrar todas las sesiones" }));
    await waitFor(() => expect(logoutAll).toHaveBeenCalledTimes(1));
  });

  it("Cancelar no cierra nada", async () => {
    renderAt("/settings/sessions");
    fireEvent.click(screen.getByRole("button", { name: "Cerrar todas las sesiones" }));
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Cancelar" }));
    expect(logoutAll).not.toHaveBeenCalled();
  });
});

describe("Zona de peligro", () => {
  it("con un servidor propio el botón está desactivado y hay enlaces a sus ajustes", () => {
    renderAt("/settings/danger", [server("s1", "Servidor ficticio", "Owner"), server("s2", "Ajeno", "Member")]);
    expect((screen.getByRole("button", { name: "Eliminar mi cuenta" }) as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getByRole("link", { name: "Servidor ficticio" }).getAttribute("href")).toBe("/servers/s1/settings");
    expect(screen.queryByRole("link", { name: "Ajeno" })).toBeNull();
  });

  it("sin servidores propios se habilita solo con la contraseña y ELIMINAR exacto", async () => {
    renderAt("/settings/danger", [server("s2", "Ajeno", "Member")]);
    const button = screen.getByRole("button", { name: "Eliminar mi cuenta" }) as HTMLButtonElement;
    fireEvent.change(screen.getByLabelText("Contraseña"), { target: { value: "clave-ficticia-1" } });
    const confirmation = screen.getByLabelText("Escribe ELIMINAR para confirmar");
    for (const wrong of ["eliminar", " ELIMINAR", "ELIMINAR ", "ELIMINA"]) {
      fireEvent.change(confirmation, { target: { value: wrong } });
      expect(button.disabled).toBe(true);
    }
    fireEvent.change(confirmation, { target: { value: "ELIMINAR" } });
    expect(button.disabled).toBe(false);
    fireEvent.click(button);
    await waitFor(() => expect(deleteAccount).toHaveBeenCalledWith("clave-ficticia-1", "ELIMINAR"));
  });

  it("un 409 recarga los servidores y muestra la lista devuelta sin cerrar la sesión", async () => {
    deleteAccount.mockRejectedValueOnce(new ApiError(409, "Conflicto", "Eres propietario.", {}, { servers: [{ id: "s9", name: "Servidor nuevo" }] }));
    // refresh() recarga la lista: aquí el servidor propio aparece tras la recarga.
    refresh.mockImplementationOnce(() => setLive([server("s9", "Servidor nuevo", "Owner")]));
    renderAt("/settings/danger", []);
    fireEvent.change(screen.getByLabelText("Contraseña"), { target: { value: "clave-ficticia-1" } });
    fireEvent.change(screen.getByLabelText("Escribe ELIMINAR para confirmar"), { target: { value: "ELIMINAR" } });
    fireEvent.click(screen.getByRole("button", { name: "Eliminar mi cuenta" }));

    const link = await screen.findByRole("link", { name: "Servidor nuevo" });
    expect(link.getAttribute("href")).toBe("/servers/s9/settings");
    expect(refresh).toHaveBeenCalledTimes(1);
    expect((screen.getByRole("button", { name: "Eliminar mi cuenta" }) as HTMLButtonElement).disabled).toBe(true);
    expect(screen.queryByText("Login")).toBeNull();
  });

  it("un 409 sin servidores válidos muestra un error y deja el botón desactivado", async () => {
    deleteAccount.mockRejectedValueOnce(new ApiError(409, "Conflicto", "Eres propietario."));
    renderAt("/settings/danger", []);
    fireEvent.change(screen.getByLabelText("Contraseña"), { target: { value: "clave-ficticia-1" } });
    fireEvent.change(screen.getByLabelText("Escribe ELIMINAR para confirmar"), { target: { value: "ELIMINAR" } });
    fireEvent.click(screen.getByRole("button", { name: "Eliminar mi cuenta" }));

    expect((await screen.findByRole("alert")).textContent).toMatch(/propietario de algún servidor/);
    expect((screen.getByRole("button", { name: "Eliminar mi cuenta" }) as HTMLButtonElement).disabled).toBe(true);
  });
});
