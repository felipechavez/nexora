import { describe, expect, it } from "vitest";
import { ApiError } from "../api/errors";
import { errorText, RATE_LIMIT_TEXT } from "../hooks";
import { isUncertain, sendErrorText } from "./sendError";

describe("errores de límite (429)", () => {
  const limit = new ApiError(429, "Demasiadas peticiones", "Too many requests");

  it("editar, borrar y pedir subidas muestran un mensaje en español", () => {
    expect(errorText(limit)).toBe(RATE_LIMIT_TEXT);
  });

  it("enviar un mensaje con 429 lo explica en español", () => {
    expect(sendErrorText(limit)).toMatch(/demasiado rápido/);
    expect(sendErrorText(limit)).not.toContain("Too many");
  });

  it("el resto de errores conserva su detalle", () => {
    expect(errorText(new ApiError(403, "x", "No puedes."))).toBe("No puedes.");
  });

  it("0, 502, 503 y 504 son resultados inciertos: el mensaje pudo crearse", () => {
    for (const status of [0, 502, 503, 504]) expect(isUncertain(new ApiError(status, "x", "y"))).toBe(true);
    for (const status of [400, 403, 429, 500]) expect(isUncertain(new ApiError(status, "x", "y"))).toBe(false);
    expect(isUncertain(new Error("x"))).toBe(false);
  });
});
