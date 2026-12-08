import { describe, expect, it } from "vitest";
import type { ModerationAction } from "../api/types";
import { actionText, describeEntry } from "./log";

const ACTIONS: ModerationAction[] = ["Kick", "Ban", "Unban", "DeleteMessage", "VoiceMute", "VoiceUnmute", "VoiceDisconnect", "VoiceStopScreen"];

describe("registro de moderación", () => {
  it("traduce todas las acciones del contrato, cada una con un texto distinto", () => {
    const texts = ACTIONS.map(actionText);
    expect(new Set(texts).size).toBe(ACTIONS.length);
    for (const [i, text] of texts.entries()) expect(text, ACTIONS[i]).not.toBe(ACTIONS[i]);
    expect(actionText("Kick")).toBe("expulsó a");
    expect(actionText("VoiceMute")).toBe("silenció en el servidor a");
  });

  it("una acción desconocida se muestra tal cual en vez de romper la lista", () => {
    expect(actionText("Algo")).toBe("Algo");
  });

  it("describe la entrada con actor y objetivo, sin contenido de mensajes", () => {
    expect(describeEntry({ action: "Ban", actorName: "Ana", targetName: "Luis" })).toBe("Ana vetó a Luis");
    expect(describeEntry({ action: "DeleteMessage", actorName: "Ana", targetName: "Luis" })).toBe("Ana borró un mensaje de Luis");
  });

  it("tolera nombres ausentes", () => {
    expect(describeEntry({ action: "Kick", actorName: "", targetName: null })).toBe("Alguien expulsó a un usuario");
  });
});
