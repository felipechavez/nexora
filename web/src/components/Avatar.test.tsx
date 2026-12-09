import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { accountApi } from "../api/client";
import { clearAvatarCache } from "../profile/avatarCache";
import { Avatar } from "./Avatar";

vi.mock("../api/client", () => ({ accountApi: { avatarUrl: vi.fn() } }));

const avatarUrl = vi.mocked(accountApi.avatarUrl);
const grant = (url: string) => ({ url, expiresAt: new Date(Date.now() + 3_600_000).toISOString() });

beforeEach(() => {
  clearAvatarCache();
  avatarUrl.mockReset();
});
afterEach(cleanup);

describe("Avatar", () => {
  it("sin avatarId muestra la inicial y no pide nada", () => {
    const { container } = render(<Avatar className="avatar" userId="u1" avatarId={null} name="ana" />);
    expect(container.textContent).toBe("A");
    expect(container.querySelector("img")).toBeNull();
    expect(avatarUrl).not.toHaveBeenCalled();
  });

  it("con avatarId muestra la imagen con la URL https prefirmada, decorativa", async () => {
    avatarUrl.mockResolvedValue(grant("https://s3.example.com/a.webp?firma=x"));
    const { container } = render(<Avatar className="avatar" userId="u1" avatarId="a1" name="Ana" />);
    await waitFor(() => expect(container.querySelector("img")).not.toBeNull());
    const img = container.querySelector("img")!;
    expect(img.getAttribute("src")).toBe("https://s3.example.com/a.webp?firma=x");
    expect(img.getAttribute("alt")).toBe("");
    expect(img.className).toBe("avatar-img");
    expect(container.firstElementChild?.getAttribute("aria-hidden")).toBe("true");
  });

  it("pinta children (punto de presencia) junto a la imagen", async () => {
    avatarUrl.mockResolvedValue(grant("https://s3.example.com/a.webp"));
    const { container } = render(<Avatar className="profile-avatar" userId="u1" avatarId="a1" name="Ana"><span data-testid="punto" /></Avatar>);
    await waitFor(() => expect(container.querySelector("img")).not.toBeNull());
    expect(screen.getByTestId("punto")).toBeTruthy();
  });

  it("si la imagen falla invalida la caché, pide otra URL una vez y, si vuelve a fallar, muestra la inicial", async () => {
    avatarUrl.mockResolvedValueOnce(grant("https://s3.example.com/1"));
    avatarUrl.mockResolvedValueOnce(grant("https://s3.example.com/2"));
    const { container } = render(<Avatar className="avatar" userId="u1" avatarId="a1" name="Ana" />);
    await waitFor(() => expect(container.querySelector("img")?.getAttribute("src")).toBe("https://s3.example.com/1"));
    fireEvent.error(container.querySelector("img")!);
    await waitFor(() => expect(container.querySelector("img")?.getAttribute("src")).toBe("https://s3.example.com/2"));
    expect(avatarUrl).toHaveBeenCalledTimes(2);
    fireEvent.error(container.querySelector("img")!);
    await waitFor(() => expect(container.querySelector("img")).toBeNull());
    expect(container.textContent).toBe("A");
    expect(avatarUrl).toHaveBeenCalledTimes(2);
  });

  it("el reintento tras un error no pisa al avatar nuevo si la clave cambió mientras tanto", async () => {
    let releaseRetry: (v: ReturnType<typeof grant>) => void = () => {};
    avatarUrl.mockResolvedValueOnce(grant("https://s3.example.com/a1"));
    avatarUrl.mockReturnValueOnce(new Promise((resolve) => { releaseRetry = resolve; }));
    avatarUrl.mockResolvedValueOnce(grant("https://s3.example.com/a2"));
    const { container, rerender } = render(<Avatar className="avatar" userId="u1" avatarId="a1" name="Ana" />);
    await waitFor(() => expect(container.querySelector("img")?.getAttribute("src")).toBe("https://s3.example.com/a1"));
    fireEvent.error(container.querySelector("img")!);
    rerender(<Avatar className="avatar" userId="u1" avatarId="a2" name="Ana" />);
    await waitFor(() => expect(container.querySelector("img")?.getAttribute("src")).toBe("https://s3.example.com/a2"));

    releaseRetry(grant("https://s3.example.com/a1-reintento"));
    await new Promise((r) => setTimeout(r, 0));

    expect(container.querySelector("img")?.getAttribute("src")).toBe("https://s3.example.com/a2");
  });

  it("el reintento resuelto tras desmontar no actualiza el estado", async () => {
    let releaseRetry: (v: ReturnType<typeof grant>) => void = () => {};
    avatarUrl.mockResolvedValueOnce(grant("https://s3.example.com/a1"));
    avatarUrl.mockReturnValueOnce(new Promise((resolve) => { releaseRetry = resolve; }));
    const errors = vi.spyOn(console, "error").mockImplementation(() => {});
    const { container, unmount } = render(<Avatar className="avatar" userId="u1" avatarId="a1" name="Ana" />);
    await waitFor(() => expect(container.querySelector("img")).not.toBeNull());
    fireEvent.error(container.querySelector("img")!);
    unmount();
    releaseRetry(grant("https://s3.example.com/otra"));
    await new Promise((r) => setTimeout(r, 0));
    expect(errors).not.toHaveBeenCalled();
    errors.mockRestore();
  });

  it("si la API no da URL (404) o no es http(s) se queda con la inicial", async () => {
    avatarUrl.mockResolvedValue(grant("data:image/png;base64,AAAA"));
    const { container } = render(<Avatar className="avatar" userId="u1" avatarId="a1" name="Ana" />);
    await waitFor(() => expect(avatarUrl).toHaveBeenCalled());
    expect(container.querySelector("img")).toBeNull();
    expect(container.textContent).toBe("A");
  });
});
