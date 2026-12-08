import { describe, expect, it } from "vitest";
import { canPublishMic, canPublishScreen } from "./permissions";

describe("permisos de publicación de LiveKit", () => {
  it("sin permisos conocidos o sin restricción por fuente se permite todo", () => {
    expect(canPublishMic(undefined)).toBe(true);
    expect(canPublishMic({ canPublish: true, canPublishSources: [] })).toBe(true);
    expect(canPublishScreen({ canPublish: true })).toBe(true);
  });

  it("el silencio de servidor quita solo el micrófono", () => {
    const muted = { canPublish: true, canPublishSources: [3, 4] };
    expect(canPublishMic(muted)).toBe(false);
    expect(canPublishScreen(muted)).toBe(true);
  });

  it("cortar la pantalla quita solo la pantalla", () => {
    const cut = { canPublish: true, canPublishSources: [2] };
    expect(canPublishMic(cut)).toBe(true);
    expect(canPublishScreen(cut)).toBe(false);
  });

  it("sin canPublish no se publica nada", () => {
    expect(canPublishMic({ canPublish: false, canPublishSources: [2] })).toBe(false);
    expect(canPublishScreen({ canPublish: false })).toBe(false);
  });
});
