import { describe, expect, it, vi } from "vitest";
import { isDisplayableImage, MAX_ATTACHMENT_BYTES, prepareUpload, uploadToStorage, validateFiles } from "./attachments";

const file = (name: string, size: number) => ({ name, size });

describe("adjuntos", () => {
  it("acepta de 1 byte a 25 MiB y rechaza vacíos y grandes", () => {
    const { accepted, errors } = validateFiles(
      [file("a.txt", 1), file("b.bin", MAX_ATTACHMENT_BYTES), file("c.bin", MAX_ATTACHMENT_BYTES + 1), file("d.txt", 0)], 0,
    );
    expect(accepted.map((f) => f.name)).toEqual(["a.txt", "b.bin"]);
    expect(errors).toHaveLength(2);
    expect(errors.join(" ")).toContain("c.bin");
  });

  it("limita a 10 por mensaje contando los ya elegidos", () => {
    const many = Array.from({ length: 5 }, (_, i) => file(`f${i}`, 10));
    expect(validateFiles(many, 8).accepted).toHaveLength(2);
    expect(validateFiles(many, 10).accepted).toHaveLength(0);
  });

  it("solo png, jpeg, gif y webp se muestran como imagen; SVG y HTML, nunca", () => {
    for (const t of ["image/png", "image/jpeg", "image/gif", "image/webp"]) expect(isDisplayableImage(t)).toBe(true);
    for (const t of ["image/svg+xml", "text/html", "application/pdf", "image/png; x=1", "image/avif"]) expect(isDisplayableImage(t)).toBe(false);
  });
});

describe("URL de subida", () => {
  const target = (expiresAt: number) => ({ attachmentId: "a", expiresAt: new Date(expiresAt).toISOString() });

  it("si la URL ya caducó la vuelve a pedir; si está vigente la usa", async () => {
    const now = 1_000_000;
    const prepare = vi.fn()
      .mockResolvedValueOnce(target(now - 1000))
      .mockResolvedValueOnce(target(now + 5 * 60_000));
    const result = await prepareUpload(prepare, () => now);
    expect(prepare).toHaveBeenCalledTimes(2);
    expect(Date.parse(result.expiresAt)).toBeGreaterThan(now);

    const fresh = vi.fn().mockResolvedValue(target(now + 5 * 60_000));
    await prepareUpload(fresh, () => now);
    expect(fresh).toHaveBeenCalledTimes(1);
  });

  it("no pide indefinidamente si el reloj y el servidor no coinciden", async () => {
    const prepare = vi.fn().mockResolvedValue(target(0));
    await prepareUpload(prepare, () => 1_000_000, 3);
    expect(prepare).toHaveBeenCalledTimes(3);
  });
});

describe("subida a S3: tiempo de inactividad", () => {
  class FakeXhr {
    static last: FakeXhr;
    upload: { onprogress: ((e: { lengthComputable: boolean; loaded: number; total: number }) => void) | null } = { onprogress: null };
    onload: (() => void) | null = null;
    onerror: (() => void) | null = null;
    onabort: (() => void) | null = null;
    status = 200;
    constructor() { FakeXhr.last = this; }
    open() {}
    setRequestHeader() {}
    send() {}
    abort() { this.onabort?.(); }
  }
  const target = { uploadUrl: "https://files.example.com/x", headers: { "Content-Type": "text/plain" } };

  it("corta una subida sin avance, pero no una lenta que sigue avanzando", async () => {
    vi.useFakeTimers();
    vi.stubGlobal("XMLHttpRequest", FakeXhr);
    try {
      const stalled = uploadToStorage(new Blob(["x"]), target, () => {}, new AbortController().signal, 1000);
      const caught = stalled.catch((e: Error) => e);
      await vi.advanceTimersByTimeAsync(1001);
      expect(((await caught) as Error).message).toMatch(/se ha detenido/);

      const slow = uploadToStorage(new Blob(["x"]), target, () => {}, new AbortController().signal, 1000);
      for (let i = 1; i <= 5; i++) {
        await vi.advanceTimersByTimeAsync(800);
        FakeXhr.last.upload.onprogress?.({ lengthComputable: true, loaded: i, total: 5 });
      }
      FakeXhr.last.onload?.();
      await expect(slow).resolves.toBeUndefined();
    } finally {
      vi.useRealTimers();
      vi.unstubAllGlobals();
    }
  });
});
