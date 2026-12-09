import { act, cleanup, fireEvent, render, renderHook, screen, waitFor, within } from "@testing-library/react";
import { useRef, useState } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Member } from "../api/types";
import { clearAvatarCache } from "../profile/avatarCache";
import { MembersDrawer } from "./MembersDrawer";
import { MEMBERS_DRAWER_ID, useMembersOpen } from "./membersOpen";

function member(displayName: string, over: Partial<Member> = {}): Member {
  return { userId: `id-${displayName}`, displayName, avatarId: null, role: "Member", joinedAt: "2026-01-01T00:00:00Z", online: false, ...over };
}

vi.mock("../api/client", () => ({
  accountApi: { avatarUrl: vi.fn(async () => ({ url: "https://s3.example.com/ana.webp", expiresAt: new Date(Date.now() + 3_600_000).toISOString() })) },
}));

const members = [
  member("Ana", { online: true, role: "Owner" }),
  member("Álvaro", { online: true }),
  member("Zoe"),
  member("Pedro"),
];
const actor = { id: "id-Ana", role: "Owner" as const };

beforeEach(() => {
  localStorage.clear();
  clearAvatarCache();
});
afterEach(cleanup);

describe("useMembersOpen", () => {
  it("está cerrado por defecto y recuerda que se abrió al volver a montar el hook", () => {
    const first = renderHook(() => useMembersOpen());
    expect(first.result.current[0]).toBe(false);
    act(() => first.result.current[1](true));
    expect(first.result.current[0]).toBe(true);
    first.unmount();

    const second = renderHook(() => useMembersOpen());
    expect(second.result.current[0]).toBe(true);
    act(() => second.result.current[1](false));
    second.unmount();
    expect(renderHook(() => useMembersOpen()).result.current[0]).toBe(false);
  });

  it("sin localStorage no se rompe: arranca cerrado y el estado vale en memoria", () => {
    vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => { throw new Error("bloqueado"); });
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new Error("bloqueado"); });
    const { result } = renderHook(() => useMembersOpen());
    expect(result.current[0]).toBe(false);
    act(() => result.current[1](true));
    expect(result.current[0]).toBe(true);
  });
});

function Harness({ onAction = vi.fn() }: { onAction?: () => void }) {
  const [open, setOpen] = useState(true);
  const toggle = useRef<HTMLButtonElement>(null);
  return (
    <>
      <button ref={toggle} type="button" aria-expanded={open} aria-controls={MEMBERS_DRAWER_ID} onClick={() => setOpen(!open)}>Miembros de la cabecera</button>
      {open && <MembersDrawer members={members} actor={actor} onAction={onAction} onClose={() => setOpen(false)} returnFocus={toggle} />}
    </>
  );
}

describe("MembersDrawer", () => {
  it("es el complementary «Miembros» con el id al que apunta aria-controls y agrupa por presencia", () => {
    render(<Harness />);
    const drawer = screen.getByRole("complementary", { name: "Miembros" });
    expect(drawer.id).toBe(MEMBERS_DRAWER_ID);
    expect(within(drawer).getByRole("heading", { name: "Miembros (4)", level: 2 })).toBeTruthy();
    expect(within(drawer).getByRole("heading", { name: "EN LÍNEA — 2" })).toBeTruthy();
    expect(within(drawer).getByRole("heading", { name: "DESCONECTADOS — 2" })).toBeTruthy();
    expect(within(drawer).getAllByRole("img", { name: "En línea" })).toHaveLength(2);
    expect(within(drawer).getAllByRole("img", { name: "Desconectado" })).toHaveLength(2);
  });

  it("Escape con el foco dentro cierra el cajón y devuelve el foco al botón de la cabecera", () => {
    render(<Harness />);
    const search = screen.getByRole("searchbox", { name: "Buscar miembros" });
    search.focus();
    fireEvent.keyDown(search, { key: "Escape" });
    expect(screen.queryByRole("complementary", { name: "Miembros" })).toBeNull();
    expect(document.activeElement).toBe(screen.getByRole("button", { name: "Miembros de la cabecera" }));
  });

  it("el botón × cierra el cajón y devuelve el foco", () => {
    render(<Harness />);
    fireEvent.click(screen.getByRole("button", { name: "Cerrar miembros" }));
    expect(screen.queryByRole("complementary", { name: "Miembros" })).toBeNull();
    expect(document.activeElement).toBe(screen.getByRole("button", { name: "Miembros de la cabecera" }));
  });

  it("la búsqueda filtra sin distinguir mayúsculas ni acentos y oculta los grupos vacíos", () => {
    render(<Harness />);
    const search = screen.getByRole("searchbox", { name: "Buscar miembros" });
    fireEvent.change(search, { target: { value: "ALVARO" } });
    expect(screen.getByRole("heading", { name: "EN LÍNEA — 1" })).toBeTruthy();
    expect(screen.queryByRole("heading", { name: /DESCONECTADOS/ })).toBeNull();
    expect(screen.getByText("Álvaro")).toBeTruthy();
    expect(screen.queryByText("Zoe")).toBeNull();

    fireEvent.change(search, { target: { value: "nadie" } });
    expect(screen.queryByRole("heading", { name: /EN LÍNEA|DESCONECTADOS/ })).toBeNull();
    expect(screen.getByText("Nadie coincide con la búsqueda")).toBeTruthy();
  });

  it("con error de carga y sin miembros muestra el aviso dentro del cajón en vez de la lista", () => {
    render(<MembersDrawer members={null} error="No se pudieron cargar los miembros" actor={actor} onAction={vi.fn()} onClose={vi.fn()} returnFocus={{ current: null }} />);
    const drawer = screen.getByRole("complementary", { name: "Miembros" });
    expect(within(drawer).getByText("No se pudieron cargar los miembros")).toBeTruthy();
    expect(within(drawer).getByRole("heading", { name: "Miembros", level: 2 })).toBeTruthy();
    expect(within(drawer).queryByRole("heading", { name: /EN LÍNEA|DESCONECTADOS/ })).toBeNull();
  });

  it("conserva los nombres accesibles de moderación y no ofrece acciones sobre uno mismo ni el propietario", () => {
    render(<Harness />);
    expect(screen.getByRole("button", { name: "Expulsar a Zoe" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Vetar a Zoe" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Vetar a Ana" })).toBeNull();
  });

  it("un miembro con avatar muestra la imagen y el que no la tiene, su inicial; la presencia sigue accesible", async () => {
    const withAvatar = [member("Ana", { online: true, avatarId: "a1" }), member("Zoe")];
    const { container } = render(<MembersDrawer members={withAvatar} actor={actor} onAction={vi.fn()} onClose={vi.fn()} returnFocus={{ current: null }} />);
    await waitFor(() => expect(container.querySelectorAll("img.avatar-img")).toHaveLength(1));
    expect(container.querySelector("img.avatar-img")?.getAttribute("src")).toBe("https://s3.example.com/ana.webp");
    const rows = container.querySelectorAll(".member-row");
    expect(rows[1]?.querySelector(".member-avatar")?.textContent).toBe("Z");
    expect(within(rows[0] as HTMLElement).getByRole("img", { name: "En línea" })).toBeTruthy();
    expect(container.querySelector(".member-avatar-wrap .member-avatar")?.getAttribute("aria-hidden")).toBe("true");
  });
});
