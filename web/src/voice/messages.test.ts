import { DisconnectReason } from "livekit-client";
import { describe, expect, it } from "vitest";
import { ApiError } from "../api/errors";
import { disconnectText, joinErrorText, micErrorText } from "./messages";

describe("mensajes de voz", () => {
  it("distingue sala llena, límite, canal inexistente y red", () => {
    expect(joinErrorText(new ApiError(409, "Conflicto", ""))).toMatch(/llena/);
    expect(joinErrorText(new ApiError(429, "Límite", ""))).toMatch(/demasiadas/);
    expect(joinErrorText(new ApiError(404, "No existe", ""))).toMatch(/ya no existe/);
    expect(joinErrorText(new ApiError(0, "Sin conexión", ""))).toMatch(/red/);
  });

  it("muestra el detalle de la API en otros errores y un texto genérico si no es de la API", () => {
    expect(joinErrorText(new ApiError(500, "Error", "Fallo interno"))).toBe("Fallo interno");
    expect(joinErrorText(new Error("x"))).toMatch(/No se pudo entrar/);
  });

  it("explica cada motivo de desconexión", () => {
    expect(disconnectText(DisconnectReason.DUPLICATE_IDENTITY)).toMatch(/otra pestaña/);
    expect(disconnectText(DisconnectReason.PARTICIPANT_REMOVED)).toMatch(/moderador te ha desconectado/);
    // Vale tanto si te desconectan como si te expulsan o vetan: no promete que se pueda volver a entrar.
    expect(disconnectText(DisconnectReason.PARTICIPANT_REMOVED)).not.toMatch(/Puedes volver a entrar\.$/);
    expect(disconnectText(DisconnectReason.PARTICIPANT_REMOVED)).toMatch(/expulsado o vetado, ya no tienes acceso/);
    expect(disconnectText(DisconnectReason.ROOM_DELETED)).toMatch(/borrado/);
    expect(disconnectText(DisconnectReason.ROOM_CLOSED)).toMatch(/cerrado/);
    expect(disconnectText(DisconnectReason.SERVER_SHUTDOWN)).toMatch(/reiniciando/);
    expect(disconnectText(undefined)).toMatch(/Se ha perdido la conexión/);
  });

  it("el micrófono denegado o ausente se explica y siempre se entra solo escuchando", () => {
    const denied = Object.assign(new Error("x"), { name: "NotAllowedError" });
    const missing = Object.assign(new Error("x"), { name: "NotFoundError" });
    expect(micErrorText(denied)).toMatch(/permiso/);
    expect(micErrorText(missing)).toMatch(/ningún micrófono/);
    expect(micErrorText(new Error("otro"))).toMatch(/solo escuchando/);
    for (const e of [denied, missing]) expect(micErrorText(e)).toMatch(/solo escuchando/);
  });
});
