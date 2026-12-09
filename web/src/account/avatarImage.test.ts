import { afterEach, describe, expect, it, vi } from "vitest";
import {
  AVATAR_MAX_BYTES, AVATAR_SIZE, AvatarImageError, SOURCE_MAX_BYTES, cropSquare, drawAvatar, encodeAvatar, pickFormat, prepareAvatar, validateSource,
} from "./avatarImage";

afterEach(() => vi.unstubAllGlobals());

const blobOf = (type: string, size: number) => new Blob([new Uint8Array(size)], { type });

/** Canvas simulado: `toBlob` devuelve lo que decida `encode(type, quality)`. */
function fakeCanvas(encode: (type: string, quality?: number) => Blob | null) {
  const calls: Array<{ type: string; quality?: number }> = [];
  return {
    calls,
    toBlob(callback: BlobCallback, type?: string, quality?: unknown) {
      const q = typeof quality === "number" ? quality : undefined;
      calls.push(q === undefined ? { type: type ?? "" } : { type: type ?? "", quality: q });
      callback(encode(type ?? "", q));
    },
  };
}

describe("validateSource", () => {
  it("acepta una imagen de hasta 10 MB", () => {
    expect(validateSource({ type: "image/jpeg", size: SOURCE_MAX_BYTES })).toBeNull();
  });
  it("rechaza lo que pasa de 10 MB", () => {
    expect(validateSource({ type: "image/png", size: SOURCE_MAX_BYTES + 1 })).toMatch(/10 MB/);
  });
  it("rechaza lo que no es una imagen", () => {
    expect(validateSource({ type: "application/pdf", size: 10 })).toMatch(/no es una imagen/);
    expect(validateSource({ type: "", size: 10 })).toMatch(/no es una imagen/);
  });
});

describe("cropSquare", () => {
  it("centra el cuadrado en una imagen apaisada (4000×3000)", () => {
    expect(cropSquare(4000, 3000)).toEqual({ sx: 500, sy: 0, side: 3000 });
  });
  it("centra el cuadrado en una imagen vertical", () => {
    expect(cropSquare(300, 500)).toEqual({ sx: 0, sy: 100, side: 300 });
  });
  it("no recorta una imagen ya cuadrada", () => {
    expect(cropSquare(256, 256)).toEqual({ sx: 0, sy: 0, side: 256 });
  });
});

describe("pickFormat", () => {
  it("usa WebP solo si el navegador lo ha codificado; si no, PNG", () => {
    expect(pickFormat("image/webp")).toBe("image/webp");
    expect(pickFormat("image/png")).toBe("image/png");
    expect(pickFormat("")).toBe("image/png");
  });
});

describe("encodeAvatar", () => {
  it("devuelve el WebP si cabe en el límite", async () => {
    const canvas = fakeCanvas((type) => blobOf(type, 1000));
    const blob = await encodeAvatar(canvas);
    expect(blob.type).toBe("image/webp");
    expect(canvas.calls).toHaveLength(1);
  });

  it("baja la calidad hasta que cabe", async () => {
    const canvas = fakeCanvas((type, quality) => blobOf(type, quality !== undefined && quality > 0.7 ? AVATAR_MAX_BYTES + 1 : 1000));
    const blob = await encodeAvatar(canvas);
    expect(blob.size).toBe(1000);
    expect(canvas.calls.map((c) => c.quality)).toEqual([0.9, 0.75, 0.6]);
  });

  it("si el navegador no codifica WebP (devuelve PNG) usa ese PNG", async () => {
    const canvas = fakeCanvas(() => blobOf("image/png", 5000));
    const blob = await encodeAvatar(canvas);
    expect(blob.type).toBe("image/png");
    expect(canvas.calls).toHaveLength(1);
  });

  it("si nada cabe, falla con un mensaje en español", async () => {
    const canvas = fakeCanvas((type) => blobOf(type, AVATAR_MAX_BYTES + 1));
    await expect(encodeAvatar(canvas)).rejects.toBeInstanceOf(AvatarImageError);
  });

  it("si el canvas no produce nada, falla", async () => {
    await expect(encodeAvatar(fakeCanvas(() => null))).rejects.toThrow(/No se pudo preparar/);
  });
});

describe("drawAvatar", () => {
  it("dibuja el recorte centrado a 256×256", () => {
    const context = { clearRect: vi.fn(), drawImage: vi.fn() };
    const canvas = { width: 0, height: 0, getContext: () => context } as unknown as HTMLCanvasElement;
    drawAvatar({ width: 4000, height: 3000 }, canvas);
    expect([canvas.width, canvas.height]).toEqual([AVATAR_SIZE, AVATAR_SIZE]);
    expect(context.drawImage).toHaveBeenCalledWith(expect.anything(), 500, 0, 3000, 3000, 0, 0, AVATAR_SIZE, AVATAR_SIZE);
  });
});

describe("prepareAvatar", () => {
  it("rechaza un archivo de más de 10 MB sin decodificarlo", async () => {
    const decode = vi.fn();
    vi.stubGlobal("createImageBitmap", decode);
    const file = new File([new Uint8Array(1)], "grande.png", { type: "image/png" });
    Object.defineProperty(file, "size", { value: SOURCE_MAX_BYTES + 1 });

    await expect(prepareAvatar(file, document.createElement("canvas"))).rejects.toThrow(/10 MB/);
    expect(decode).not.toHaveBeenCalled();
  });

  it("rechaza lo que no es una imagen sin decodificarlo", async () => {
    const decode = vi.fn();
    vi.stubGlobal("createImageBitmap", decode);
    await expect(prepareAvatar(new File(["x"], "nota.txt", { type: "text/plain" }), document.createElement("canvas"))).rejects.toThrow(/no es una imagen/);
    expect(decode).not.toHaveBeenCalled();
  });

  it("decodifica con createImageBitmap, sin <img> ni URL blob:, y libera el bitmap", async () => {
    const bitmap = { width: 4000, height: 3000, close: vi.fn() };
    vi.stubGlobal("createImageBitmap", vi.fn(async () => bitmap));
    const createObjectURL = vi.fn();
    vi.stubGlobal("URL", { ...URL, createObjectURL });
    const context = { clearRect: vi.fn(), drawImage: vi.fn() };
    const canvas = {
      width: 0, height: 0, getContext: () => context,
      toBlob: (callback: BlobCallback, type?: string) => callback(blobOf(type ?? "image/png", 2000)),
    } as unknown as HTMLCanvasElement;
    const create = vi.spyOn(document, "createElement");

    const blob = await prepareAvatar(new File([new Uint8Array(10)], "foto.jpg", { type: "image/jpeg" }), canvas);

    expect(blob.size).toBeLessThanOrEqual(AVATAR_MAX_BYTES);
    expect(context.drawImage).toHaveBeenCalled();
    expect(bitmap.close).toHaveBeenCalled();
    expect(createObjectURL).not.toHaveBeenCalled();
    expect(create).not.toHaveBeenCalledWith("img");
    create.mockRestore();
  });

  it("si el navegador no puede decodificar el archivo, lo dice", async () => {
    vi.stubGlobal("createImageBitmap", vi.fn(async () => { throw new Error("corrupto"); }));
    await expect(prepareAvatar(new File([new Uint8Array(10)], "roto.png", { type: "image/png" }), document.createElement("canvas")))
      .rejects.toThrow(/No se pudo leer la imagen/);
  });
});
