import { Track } from "livekit-client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { SCREEN_CAPTURE, SCREEN_PUBLISH, isScreenShareCancel, supportsScreenShare, wantsSubscription } from "./screen";

afterEach(() => vi.unstubAllGlobals());

describe("wantsSubscription", () => {
  it("el micrófono siempre; la pantalla y su audio solo si se mira; la cámara nunca", () => {
    expect(wantsSubscription(Track.Source.Microphone, false)).toBe(true);
    expect(wantsSubscription(Track.Source.ScreenShare, false)).toBe(false);
    expect(wantsSubscription(Track.Source.ScreenShareAudio, false)).toBe(false);
    expect(wantsSubscription(Track.Source.ScreenShare, true)).toBe(true);
    expect(wantsSubscription(Track.Source.ScreenShareAudio, true)).toBe(true);
    expect(wantsSubscription(Track.Source.Camera, true)).toBe(false);
    expect(wantsSubscription(Track.Source.Unknown, true)).toBe(false);
  });
});

describe("isScreenShareCancel", () => {
  it("cerrar el diálogo del navegador es una cancelación, lo demás no", () => {
    expect(isScreenShareCancel(Object.assign(new Error("x"), { name: "NotAllowedError" }))).toBe(true);
    expect(isScreenShareCancel(Object.assign(new Error("x"), { name: "AbortError" }))).toBe(true);
    expect(isScreenShareCancel(Object.assign(new Error("x"), { name: "NotReadableError" }))).toBe(false);
    expect(isScreenShareCancel("texto")).toBe(false);
  });
});

describe("supportsScreenShare", () => {
  it("depende de getDisplayMedia (no existe en el móvil)", () => {
    vi.stubGlobal("navigator", { mediaDevices: {} });
    expect(supportsScreenShare()).toBe(false);
    vi.stubGlobal("navigator", { mediaDevices: { getDisplayMedia: () => Promise.resolve() } });
    expect(supportsScreenShare()).toBe(true);
    vi.stubGlobal("navigator", {});
    expect(supportsScreenShare()).toBe(false);
  });
});

describe("opciones de captura y publicación", () => {
  it("prioriza la nitidez del texto y publica con simulcast ordenado de menor a mayor", () => {
    expect(SCREEN_CAPTURE).toMatchObject({ audio: true, contentHint: "detail" });
    expect(SCREEN_CAPTURE.resolution).toMatchObject({ width: 1920, height: 1080 });
    expect(SCREEN_PUBLISH.simulcast).toBe(true);
    const layers = SCREEN_PUBLISH.screenShareSimulcastLayers!;
    expect(layers.map((l) => l.height)).toEqual([...layers.map((l) => l.height)].sort((a, b) => a - b));
    expect(layers.every((l) => l.height < 1080)).toBe(true);
  });
});
