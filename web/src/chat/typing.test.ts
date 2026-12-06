import { describe, expect, it, vi } from "vitest";
import { addTyping, createTypingThrottle, pruneTyping, removeTyping, typingLabel, TYPING_TTL_MS } from "./typing";

describe("escribiendo", () => {
  it("el throttle envía como mucho una vez cada 3 s", () => {
    const send = vi.fn();
    let now = 1000;
    const throttle = createTypingThrottle(send, () => now);
    throttle.ping();
    now += 1000; throttle.ping();
    now += 1999; throttle.ping();
    expect(send).toHaveBeenCalledTimes(1);
    now += 1; throttle.ping();
    expect(send).toHaveBeenCalledTimes(2);
  });

  it("el indicador caduca a los ~8 s sin eventos y un evento nuevo lo renueva", () => {
    let map = addTyping({}, { id: "u", displayName: "Ana" }, 0);
    expect(typingLabel(map)).toBe("Ana está escribiendo…");
    expect(pruneTyping(map, TYPING_TTL_MS - 1)).toBe(map);
    map = addTyping(map, { id: "u", displayName: "Ana" }, 5000);
    expect(typingLabel(pruneTyping(map, TYPING_TTL_MS + 1))).not.toBeNull();
    expect(typingLabel(pruneTyping(map, 5000 + TYPING_TTL_MS))).toBeNull();
  });

  it("varios usuarios y quitar al recibir su mensaje", () => {
    let map = addTyping({}, { id: "a", displayName: "Ana" }, 0);
    map = addTyping(map, { id: "b", displayName: "Luis" }, 0);
    expect(typingLabel(map)).toBe("Varios están escribiendo…");
    map = removeTyping(map, "a");
    expect(typingLabel(map)).toBe("Luis está escribiendo…");
    expect(removeTyping(map, "zz")).toBe(map);
  });
});
