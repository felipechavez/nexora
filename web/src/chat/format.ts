import type { Message } from "../api/types";

const GROUP_WINDOW_MS = 5 * 60 * 1000;

export type Row =
  | { kind: "day"; key: string; label: string }
  | { kind: "message"; key: string; message: Message; grouped: boolean };

function dayKey(date: Date): string {
  return `${date.getFullYear()}-${date.getMonth()}-${date.getDate()}`;
}

export function dayLabel(date: Date, now = new Date()): string {
  const yesterday = new Date(now);
  yesterday.setDate(now.getDate() - 1);
  if (dayKey(date) === dayKey(now)) return "Hoy";
  if (dayKey(date) === dayKey(yesterday)) return "Ayer";
  return date.toLocaleDateString("es", { weekday: "long", day: "numeric", month: "long", year: "numeric" });
}

export function timeLabel(iso: string): string {
  return new Date(iso).toLocaleTimeString("es", { hour: "2-digit", minute: "2-digit" });
}

/** Intercala separadores por día y marca como agrupados los mensajes consecutivos del mismo autor. */
export function buildRows(messages: readonly Message[], now = new Date()): Row[] {
  const rows: Row[] = [];
  let previous: Message | null = null;
  for (const message of messages) {
    const created = new Date(message.createdAt);
    const newDay = !previous || dayKey(new Date(previous.createdAt)) !== dayKey(created);
    if (newDay) rows.push({ kind: "day", key: `day-${dayKey(created)}`, label: dayLabel(created, now) });
    const grouped =
      !newDay && previous !== null && !previous.deleted && !message.deleted &&
      previous.author.id === message.author.id &&
      created.getTime() - new Date(previous.createdAt).getTime() < GROUP_WINDOW_MS;
    rows.push({ kind: "message", key: message.id, message, grouped });
    previous = message;
  }
  return rows;
}
