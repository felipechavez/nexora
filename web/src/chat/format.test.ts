import { describe, expect, it } from "vitest";
import { buildRows } from "./format";
import { msg } from "./testData";

describe("filas del chat", () => {
  it("agrupa consecutivos del mismo autor y separa por día", () => {
    const next = msg(2, { author: { id: "u3", displayName: "Eva" } });
    const nextDay = msg(4, { createdAt: new Date(2026, 0, 3, 10).toISOString(), author: { id: "u3", displayName: "Eva" } });
    const first = msg(1, { createdAt: new Date(2026, 0, 2, 10, 0).toISOString() });
    const second = msg(2, { createdAt: new Date(2026, 0, 2, 10, 1).toISOString() });
    const third = { ...next, createdAt: new Date(2026, 0, 2, 10, 2).toISOString() };
    const rows = buildRows([first, second, third, nextDay], new Date(2026, 0, 3, 12));
    expect(rows.map((r) => (r.kind === "day" ? `día:${r.label}` : `msg:${r.grouped}`))).toEqual([
      expect.stringMatching(/^día:/), "msg:false", "msg:true", "msg:false", "día:Hoy", "msg:false",
    ]);
  });
});
