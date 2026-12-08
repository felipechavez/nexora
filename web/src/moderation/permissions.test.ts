import { describe, expect, it } from "vitest";
import type { Role } from "../api/types";
import { canModerate, isModerator } from "./permissions";

const actor = (role: Role, id: string | undefined = "yo") => ({ id, role });
const target = (role: Role, id = "otro") => ({ id, role });

describe("jerarquía de moderación", () => {
  it("solo Admin y Owner moderan", () => {
    expect(isModerator("Member")).toBe(false);
    expect(isModerator("Admin")).toBe(true);
    expect(isModerator("Owner")).toBe(true);
  });

  it("un Member no modera a nadie", () => {
    for (const role of ["Member", "Admin", "Owner"] as const) expect(canModerate(actor("Member"), target(role))).toBe(false);
  });

  it("un Admin solo modera a un Member", () => {
    expect(canModerate(actor("Admin"), target("Member"))).toBe(true);
    expect(canModerate(actor("Admin"), target("Admin"))).toBe(false);
    expect(canModerate(actor("Admin"), target("Owner"))).toBe(false);
  });

  it("el Owner modera a Admin y a Member, no a otro Owner", () => {
    expect(canModerate(actor("Owner"), target("Member"))).toBe(true);
    expect(canModerate(actor("Owner"), target("Admin"))).toBe(true);
    expect(canModerate(actor("Owner"), target("Owner"))).toBe(false);
  });

  it("nadie se modera a sí mismo, y sin usuario conocido no se ofrece nada", () => {
    expect(canModerate(actor("Owner", "yo"), target("Member", "yo"))).toBe(false);
    expect(canModerate(actor("Admin", "yo"), target("Member", "yo"))).toBe(false);
    expect(canModerate({ id: undefined, role: "Owner" }, target("Member"))).toBe(false);
  });
});
