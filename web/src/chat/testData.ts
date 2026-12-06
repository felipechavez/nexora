import type { Message } from "../api/types";

/** Ids tipo Guid v7: crecen con `n`. */
export const id = (n: number) => `0190${String(n).padStart(4, "0")}-0000-7000-8000-000000000000`;

export function msg(n: number, over: Partial<Message> = {}): Message {
  return {
    id: id(n), channelId: "c1", author: { id: "u2", displayName: "Luis" }, content: `mensaje ${n}`,
    createdAt: new Date(Date.UTC(2026, 0, 1, 10, n)).toISOString(), editedAt: null, deleted: false, mentions: [], attachments: [], ...over,
  };
}
