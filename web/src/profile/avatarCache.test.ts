import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { accountApi } from "../api/client";
import { ApiError } from "../api/errors";
import { clearAvatarCache, getAvatarUrl, invalidateAvatar } from "./avatarCache";

vi.mock("../api/client", () => ({ accountApi: { avatarUrl: vi.fn() } }));

const avatarUrl = vi.mocked(accountApi.avatarUrl);
const inMinutes = (minutes: number) => new Date(Date.now() + minutes * 60_000).toISOString();

beforeEach(() => {
  clearAvatarCache();
  avatarUrl.mockReset();
});
afterEach(() => vi.useRealTimers());

describe("avatarCache", () => {
  it("20 lecturas simultáneas del mismo avatar hacen una sola petición", async () => {
    avatarUrl.mockResolvedValue({ url: "https://s3.example.com/a.webp?firma=x", expiresAt: inMinutes(60) });
    const urls = await Promise.all(Array.from({ length: 20 }, () => getAvatarUrl("u1", "a1")));
    expect(avatarUrl).toHaveBeenCalledTimes(1);
    expect(urls.every((u) => u === "https://s3.example.com/a.webp?firma=x")).toBe(true);
  });

  it("reutiliza la URL mientras vale y la pide de nuevo con menos de 60 s para caducar", async () => {
    vi.useFakeTimers();
    avatarUrl.mockResolvedValueOnce({ url: "https://s3.example.com/1", expiresAt: inMinutes(10) });
    avatarUrl.mockResolvedValueOnce({ url: "https://s3.example.com/2", expiresAt: inMinutes(70) });
    expect(await getAvatarUrl("u1", "a1")).toBe("https://s3.example.com/1");
    await vi.advanceTimersByTimeAsync(5 * 60_000);
    expect(await getAvatarUrl("u1", "a1")).toBe("https://s3.example.com/1");
    expect(avatarUrl).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(4 * 60_000 + 30_000); // quedan 30 s
    expect(await getAvatarUrl("u1", "a1")).toBe("https://s3.example.com/2");
    expect(avatarUrl).toHaveBeenCalledTimes(2);
  });

  it("la caché es por userId:avatarId: otro avatarId pide otra URL", async () => {
    avatarUrl.mockResolvedValue({ url: "https://s3.example.com/x", expiresAt: inMinutes(60) });
    await getAvatarUrl("u1", "a1");
    await getAvatarUrl("u1", "a2");
    expect(avatarUrl).toHaveBeenCalledTimes(2);
  });

  it("descarta las URL cuyo esquema no es http ni https", async () => {
    avatarUrl.mockResolvedValue({ url: "javascript:alert(1)", expiresAt: inMinutes(60) });
    expect(await getAvatarUrl("u1", "a1")).toBeNull();
    clearAvatarCache();
    avatarUrl.mockResolvedValue({ url: "data:image/png;base64,AAAA", expiresAt: inMinutes(60) });
    expect(await getAvatarUrl("u1", "a1")).toBeNull();
  });

  it("devuelve null si la petición falla (404) y no repite la petición enseguida", async () => {
    avatarUrl.mockRejectedValue(new ApiError(404, "No encontrado", ""));
    expect(await getAvatarUrl("u1", "a1")).toBeNull();
    expect(await getAvatarUrl("u1", "a1")).toBeNull();
    expect(avatarUrl).toHaveBeenCalledTimes(1);
  });

  it("invalidar fuerza una petición nueva", async () => {
    avatarUrl.mockResolvedValue({ url: "https://s3.example.com/x", expiresAt: inMinutes(60) });
    await getAvatarUrl("u1", "a1");
    invalidateAvatar("u1", "a1");
    await getAvatarUrl("u1", "a1");
    expect(avatarUrl).toHaveBeenCalledTimes(2);
  });
});
