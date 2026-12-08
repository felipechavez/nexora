import { describe, expect, it } from "vitest";
import { ApiError } from "../api/errors";
import { moderationErrorText } from "./errors";

describe("errores de moderación", () => {
  it("explica cada rechazo del contrato", () => {
    expect(moderationErrorText(new ApiError(400, "x", ""))).toMatch(/ti mismo/);
    expect(moderationErrorText(new ApiError(403, "x", ""))).toMatch(/rol inferior/);
    expect(moderationErrorText(new ApiError(404, "x", ""))).toMatch(/ya no existe/);
    expect(moderationErrorText(new ApiError(409, "x", ""))).toMatch(/canal de voz/);
    expect(moderationErrorText(new ApiError(502, "x", ""))).toMatch(/servidor de voz/);
  });

  it("el límite y otros errores usan el texto general", () => {
    expect(moderationErrorText(new ApiError(429, "x", ""))).toMatch(/demasiadas acciones/);
    expect(moderationErrorText(new Error("boom"))).toBe("boom");
  });
});
