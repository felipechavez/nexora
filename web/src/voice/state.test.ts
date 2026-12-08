import { describe, expect, it } from "vitest";
import type { VoiceParticipant } from "../api/types";
import {
  applyVoiceSnapshot, applyVoiceState, emptyVoiceStates, participantsOf, removeVoiceChannel, type VoiceChannelState,
} from "./state";

const p = (userId: string, extra: Partial<VoiceParticipant> = {}): VoiceParticipant => ({
  userId, displayName: `Usuario ${userId}`, selfMute: false, selfDeaf: false, screenSharing: false, serverMuted: false, ...extra,
});
const state = (version: number, participants: VoiceParticipant[], channelId = "c1"): VoiceChannelState => ({
  serverId: "s1", channelId, version, participants,
});

describe("estado de voz: silencio de servidor", () => {
  it("serverMuted viaja con el estado completo: se aplica, se conserva al reconectar y se quita con la versión siguiente", () => {
    let s = applyVoiceState(emptyVoiceStates, state(1, [p("a"), p("b")]));
    s = applyVoiceState(s, state(2, [p("a"), p("b", { serverMuted: true })]));
    expect(participantsOf(s, "c1").map((x) => x.serverMuted)).toEqual([false, true]);
    // Un evento viejo no lo deshace.
    expect(applyVoiceState(s, state(1, [p("a"), p("b")]))).toBe(s);
    s = applyVoiceState(s, state(3, [p("a"), p("b", { serverMuted: false })]));
    expect(participantsOf(s, "c1").map((x) => x.serverMuted)).toEqual([false, false]);
  });
});

describe("estado de voz: versiones", () => {
  it("acepta un canal nuevo", () => {
    const s = applyVoiceState(emptyVoiceStates, state(5, [p("a")]));
    expect(participantsOf(s, "c1")).toEqual([p("a")]);
  });

  it("una versión mayor reemplaza el estado completo, no lo mezcla", () => {
    let s = applyVoiceState(emptyVoiceStates, state(5, [p("a"), p("b")]));
    s = applyVoiceState(s, state(6, [p("b", { selfMute: true })]));
    expect(participantsOf(s, "c1")).toEqual([p("b", { selfMute: true })]);
  });

  it("descarta una versión menor o igual y devuelve el mismo objeto", () => {
    const s = applyVoiceState(emptyVoiceStates, state(5, [p("a")]));
    expect(applyVoiceState(s, state(4, []))).toBe(s);
    expect(applyVoiceState(s, state(5, [p("z")]))).toBe(s);
    expect(participantsOf(s, "c1")).toEqual([p("a")]);
  });

  it("un canal que queda vacío con versión mayor se vacía y conserva la versión", () => {
    let s = applyVoiceState(emptyVoiceStates, state(5, [p("a")]));
    s = applyVoiceState(s, state(6, []));
    expect(participantsOf(s, "c1")).toEqual([]);
    expect(applyVoiceState(s, state(5, [p("a")]))).toBe(s);
  });

  it("cada canal lleva su propia versión", () => {
    let s = applyVoiceState(emptyVoiceStates, state(100, [p("a")], "c1"));
    s = applyVoiceState(s, state(3, [p("b")], "c2"));
    expect(participantsOf(s, "c1")).toEqual([p("a")]);
    expect(participantsOf(s, "c2")).toEqual([p("b")]);
  });

  it("no muta el estado anterior", () => {
    const before = applyVoiceState(emptyVoiceStates, state(1, [p("a")]));
    applyVoiceState(before, state(2, []));
    expect(participantsOf(before, "c1")).toEqual([p("a")]);
  });
});

describe("estado de voz: orden y reemplazo", () => {
  it("conserva el orden de entrada que manda la API", () => {
    const s = applyVoiceState(emptyVoiceStates, state(1, [p("z"), p("a"), p("m")]));
    expect(participantsOf(s, "c1").map((x) => x.userId)).toEqual(["z", "a", "m"]);
  });

  it("GET /voice aplica cada canal con la regla de versiones (un evento más nuevo no se pisa)", () => {
    let s = applyVoiceState(emptyVoiceStates, state(10, [p("a"), p("b")]));
    s = applyVoiceSnapshot(s, "s1", [
      { channelId: "c1", version: 9, participants: [p("a")] },
      { channelId: "c2", version: 4, participants: [p("c")] },
    ]);
    expect(participantsOf(s, "c1").map((x) => x.userId)).toEqual(["a", "b"]);
    expect(participantsOf(s, "c2").map((x) => x.userId)).toEqual(["c"]);
    expect(s["c2"]?.serverId).toBe("s1");
  });

  it("tras reconectar, el estado de GET /voice más nuevo reemplaza al antiguo", () => {
    let s = applyVoiceState(emptyVoiceStates, state(10, [p("a"), p("b")]));
    s = applyVoiceSnapshot(s, "s1", [{ channelId: "c1", version: 12, participants: [p("b", { selfDeaf: true, selfMute: true })] }]);
    expect(participantsOf(s, "c1")).toEqual([p("b", { selfDeaf: true, selfMute: true })]);
  });

  it("removeVoiceChannel olvida el canal y es idempotente", () => {
    const s = applyVoiceState(emptyVoiceStates, state(1, [p("a")]));
    const sin = removeVoiceChannel(s, "c1");
    expect(participantsOf(sin, "c1")).toEqual([]);
    expect(removeVoiceChannel(sin, "c1")).toBe(sin);
  });

  it("un canal desconocido no tiene participantes", () => {
    expect(participantsOf(emptyVoiceStates, "nada")).toEqual([]);
  });
});
