import { describe, expect, it } from "vitest";
import type { Member } from "../api/types";
import { groupMembers, normalize } from "./members";

function member(displayName: string, online?: boolean): Member {
  return { userId: `id-${displayName}`, displayName, avatarId: null, role: "Member", joinedAt: "2026-01-01T00:00:00Z", online };
}

const names = (members: Member[]) => members.map((m) => m.displayName);

describe("normalize", () => {
  it("pasa a minúsculas y quita los diacríticos", () => {
    expect(normalize("JOSÉ Ñandú")).toBe("jose nandu");
  });
});

describe("groupMembers", () => {
  const members = [member("Zoe", false), member("Álvaro", true), member("beatriz", true), member("Carlos"), member("Ana", false)];

  it("separa en línea y desconectados y ordena por nombre dentro de cada grupo", () => {
    const { online, offline } = groupMembers(members, "");
    expect(names(online)).toEqual(["Álvaro", "beatriz"]);
    expect(names(offline)).toEqual(["Ana", "Carlos", "Zoe"]);
  });

  it("filtra sin distinguir mayúsculas ni acentos", () => {
    expect(names(groupMembers(members, "ALVARO").online)).toEqual(["Álvaro"]);
    expect(names(groupMembers(members, "álv").online)).toEqual(["Álvaro"]);
    expect(names(groupMembers(members, "  an ").offline)).toEqual(["Ana"]);
  });

  it("devuelve grupos vacíos si nadie coincide o no hay miembros", () => {
    expect(groupMembers(members, "zzz")).toEqual({ online: [], offline: [] });
    expect(groupMembers([], "")).toEqual({ online: [], offline: [] });
  });

  it("un grupo puede quedar vacío mientras el otro tiene resultados", () => {
    const { online, offline } = groupMembers(members, "zoe");
    expect(online).toEqual([]);
    expect(names(offline)).toEqual(["Zoe"]);
  });
});
