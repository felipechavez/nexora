import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { messagesApi } from "../api/client";
import { ChatChannel } from "./ChatChannel";
import { msg } from "./testData";

vi.mock("../api/client", () => ({
  messagesApi: { list: vi.fn(), create: vi.fn(), edit: vi.fn(), remove: vi.fn() },
  attachmentsApi: { prepare: vi.fn() },
}));
vi.mock("../realtime/RealtimeContext", () => ({
  useRealtime: () => ({ ready: true, client: null }),
  useRealtimeEvent: () => undefined,
}));
vi.mock("../auth/AuthContext", () => ({ useAuth: () => ({ user: { id: "u1", displayName: "Usuario Ficticio" } }) }));
vi.mock("./UnreadContext", () => ({ useUnread: () => ({ setViewing: vi.fn(), markRead: vi.fn() }) }));

const channel = { id: "c1", name: "general" };

function renderChannel() {
  return render(<ChatChannel serverId="s1" channel={channel} members={[]} canModerate={false} />);
}

beforeEach(() => {
  vi.mocked(messagesApi.list).mockReset();
  vi.mocked(messagesApi.create).mockReset();
});
afterEach(cleanup);

describe("ChatChannel: canal vacío", () => {
  beforeEach(() => {
    vi.mocked(messagesApi.list).mockResolvedValue({ items: [], hasMore: false });
  });

  it("muestra el estado vacío con su título (nunca un h1), el texto y tres sugerencias", async () => {
    renderChannel();
    expect(await screen.findByText("Aquí empieza #general")).toBeTruthy();
    expect(screen.getByText("Un canal limpio. Rompe el hielo y marca el tono de la conversación.")).toBeTruthy();
    for (const label of ["¡Hola a todos!", "Presentaos aquí", "Normas del servidor"]) {
      expect(screen.getByRole("button", { name: label })).toBeTruthy();
    }
    expect(screen.queryAllByRole("heading", { level: 1 })).toHaveLength(0);
    expect(screen.queryByText("Principio de #general")).toBeNull();
  });

  it("pulsar una sugerencia deja el texto en el compositor, con el foco y el cursor al final, y no envía", async () => {
    renderChannel();
    fireEvent.click(await screen.findByRole("button", { name: "Presentaos aquí" }));
    const box = screen.getByRole("textbox", { name: "Mensaje en general" }) as HTMLTextAreaElement;
    expect(box.value).toBe("Presentaos aquí");
    expect(document.activeElement).toBe(box);
    expect(box.selectionStart).toBe("Presentaos aquí".length);
    expect(box.selectionEnd).toBe("Presentaos aquí".length);
    expect(messagesApi.create).not.toHaveBeenCalled();
    // El botón de enviar queda habilitado (hay texto), pero nadie lo ha pulsado.
    expect((screen.getByRole("button", { name: "Enviar" }) as HTMLButtonElement).disabled).toBe(false);
  });

  it("Enviar está apagado con el compositor vacío", async () => {
    renderChannel();
    await screen.findByText("Aquí empieza #general");
    expect((screen.getByRole("button", { name: "Enviar" }) as HTMLButtonElement).disabled).toBe(true);
  });
});

describe("ChatChannel: con mensajes", () => {
  it("no muestra el estado vacío y sí el separador «Principio de #canal»", async () => {
    vi.mocked(messagesApi.list).mockResolvedValue({ items: [msg(1)], hasMore: false });
    renderChannel();
    expect(await screen.findByText("Principio de #general")).toBeTruthy();
    await waitFor(() => expect(screen.getByText("mensaje 1")).toBeTruthy());
    expect(screen.queryByText("Aquí empieza #general")).toBeNull();
    expect(screen.queryByRole("button", { name: "¡Hola a todos!" })).toBeNull();
  });
});
