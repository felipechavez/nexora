import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { attachmentsApi } from "../api/client";
import { AttachmentView } from "./AttachmentView";

const image = { id: "a1", fileName: "foto.png", contentType: "image/png", size: 10 };
const file = { id: "a2", fileName: "nota.txt", contentType: "text/plain", size: 10 };
const expiresAt = new Date(Date.now() + 300_000).toISOString();

function mockUrl(url: string) {
  return vi.spyOn(attachmentsApi, "download").mockResolvedValue({ url, expiresAt });
}

describe("URL de adjuntos", () => {
  afterEach(() => vi.restoreAllMocks());

  it("una miniatura con URL javascript: o data: no genera img ni enlace", async () => {
    for (const bad of ["javascript:alert(1)", "data:text/html,<b>x</b>"]) {
      mockUrl(bad);
      const { container, unmount } = render(<AttachmentView serverId="s" channelId="c" attachment={image} />);
      await screen.findByText(/No se pudo cargar/);
      expect(container.querySelector("img, a")).toBeNull();
      unmount();
    }
  });

  it("una miniatura con URL https sí se muestra", async () => {
    mockUrl("https://files.example.com/x?sig=1");
    const { container } = render(<AttachmentView serverId="s" channelId="c" attachment={image} />);
    await waitFor(() => expect(container.querySelector("img")?.getAttribute("src")).toBe("https://files.example.com/x?sig=1"));
  });

  it("la descarga con URL javascript: muestra un error y no crea ningún enlace", async () => {
    mockUrl("javascript:alert(1)");
    const created = vi.spyOn(document, "createElement");
    render(<AttachmentView serverId="s" channelId="c" attachment={file} />);
    fireEvent.click(screen.getByRole("button", { name: /Descargar nota\.txt/ }));
    await screen.findByText(/no es válida/);
    expect(created).not.toHaveBeenCalledWith("a");
  });
});
