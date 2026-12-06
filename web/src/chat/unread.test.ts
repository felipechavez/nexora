import { describe, expect, it } from "vitest";
import {
  allTotals, applyMessageCreated, clearChannel, emptyUnread, formatCount, removeChannel, removeServer, serverTotals,
  reconcileServerUnread, setServerUnread, titleFor,
} from "./unread";
import { msg } from "./testData";

const ctx = { userId: "me", viewing: null };

describe("no leídos", () => {
  it("GET /unread sustituye los contadores del servidor", () => {
    const s = setServerUnread(emptyUnread, "s1", [{ channelId: "c1", unreadCount: 3, mentionCount: 1 }]);
    expect(serverTotals(s, "s1")).toEqual({ unread: 3, mentions: 1 });
    expect(serverTotals(setServerUnread(s, "s1", []), "s1")).toEqual({ unread: 0, mentions: 0 });
  });

  it("un mensaje ajeno en un canal no abierto suma; una mención suma también a menciones", () => {
    let s = applyMessageCreated(emptyUnread, "s1", msg(1), ctx);
    s = applyMessageCreated(s, "s1", msg(2, { mentions: ["me"] }), ctx);
    expect(s["s1"]!["c1"]).toEqual({ unread: 2, mentions: 1 });
  });

  it("no cuentan los mensajes propios, los del canal que se está viendo ni los borrados", () => {
    expect(applyMessageCreated(emptyUnread, "s1", msg(1, { author: { id: "me", displayName: "Yo" } }), ctx)).toBe(emptyUnread);
    const viewing = { userId: "me", viewing: { serverId: "s1", channelId: "c1" } };
    expect(applyMessageCreated(emptyUnread, "s1", msg(1), viewing)).toBe(emptyUnread);
    expect(applyMessageCreated(emptyUnread, "s1", msg(1, { deleted: true }), ctx)).toBe(emptyUnread);
    // Otro servidor con el mismo id de canal no se considera visto.
    expect(applyMessageCreated(emptyUnread, "s2", msg(1), viewing)["s2"]!["c1"]!.unread).toBe(1);
  });

  it("marcar leído pone el canal a cero; borrar canal o servidor los quita; se suman los servidores", () => {
    let s = applyMessageCreated(emptyUnread, "s1", msg(1, { mentions: ["me"] }), ctx);
    s = applyMessageCreated(s, "s2", msg(2), ctx);
    expect(allTotals(s)).toEqual({ unread: 2, mentions: 1 });
    s = clearChannel(s, "s1", "c1");
    expect(serverTotals(s, "s1")).toEqual({ unread: 0, mentions: 0 });
    expect(serverTotals(removeChannel(s, "s2", "c1"), "s2").unread).toBe(0);
    expect(removeServer(s, "s2")["s2"]).toBeUndefined();
  });

  it("formato del contador y del título", () => {
    expect(formatCount(99)).toBe("99");
    expect(formatCount(100)).toBe("99+");
    expect(titleFor("Nexora", { unread: 5, mentions: 0 })).toBe("(5) Nexora");
    expect(titleFor("Nexora", { unread: 5, mentions: 2 })).toBe("(2) Nexora");
    expect(titleFor("Nexora", { unread: 0, mentions: 0 })).toBe("Nexora");
  });
});

describe("carrera entre GET /unread y los eventos", () => {
  const counts = [{ channelId: "c1", unreadCount: 5, mentionCount: 2 }, { channelId: "c2", unreadCount: 1, mentionCount: 0 }];
  const local = { s1: { c1: { unread: 0, mentions: 0 }, c2: { unread: 4, mentions: 0 } } };

  it("no reabre un canal que se marcó como leído después de lanzar el GET", () => {
    const touches = new Map([["c1", { read: true, created: false }]]);
    const result = reconcileServerUnread(local, "s1", counts, touches);
    expect(result["s1"]!["c1"]).toEqual({ unread: 0, mentions: 0 });
    expect(result["s1"]!["c2"]).toEqual({ unread: 1, mentions: 0 }); // sin tocar: manda el servidor
  });

  it("no pierde un MessageCreated que llegó durante el GET ni lo cuenta dos veces", () => {
    const touches = new Map([["c2", { read: false, created: true }]]);
    // El servidor aún no lo contaba (1) y el cliente ya sumó (4): se queda el mayor.
    expect(reconcileServerUnread(local, "s1", counts, touches)["s1"]!["c2"]!.unread).toBe(4);
    // El servidor sí lo contaba (7): no se suma otra vez.
    const server = [{ channelId: "c2", unreadCount: 7, mentionCount: 0 }];
    expect(reconcileServerUnread(local, "s1", server, touches)["s1"]!["c2"]!.unread).toBe(7);
  });

  it("sin cambios locales, la respuesta sustituye todo", () => {
    expect(reconcileServerUnread(local, "s1", counts, new Map())["s1"]).toEqual({
      c1: { unread: 5, mentions: 2 }, c2: { unread: 1, mentions: 0 },
    });
  });
});
