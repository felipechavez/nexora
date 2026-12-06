import type { Message, UnreadCount } from "../api/types";

export interface ChannelUnread {
  unread: number;
  mentions: number;
}

/** serverId -> channelId -> contadores. */
export type UnreadState = Record<string, Record<string, ChannelUnread>>;

export const emptyUnread: UnreadState = {};

/** Sustituye los contadores de un servidor por los de `GET /unread`. */
export function setServerUnread(state: UnreadState, serverId: string, counts: readonly UnreadCount[]): UnreadState {
  const channels: Record<string, ChannelUnread> = {};
  for (const c of counts) channels[c.channelId] = { unread: c.unreadCount, mentions: c.mentionCount };
  return { ...state, [serverId]: channels };
}

/** Lo que pasó localmente en un canal mientras `GET /unread` estaba en vuelo. */
export interface Touch {
  /** Se marcó como leído: la respuesta del servidor puede traer una cuenta anterior a esa lectura. */
  read: boolean;
  /** Llegó un mensaje por SignalR: la respuesta puede o no incluirlo. */
  created: boolean;
}

/**
 * Aplica la respuesta de `GET /unread` sin pisar lo ocurrido mientras se esperaba:
 * - canal leído durante la petición: manda el estado local (no se reabre un canal ya leído);
 * - canal con mensajes nuevos durante la petición: se toma el mayor de ambos (no se pierde el evento ni se cuenta dos veces);
 * - el resto: manda el servidor.
 */
export function reconcileServerUnread(
  state: UnreadState, serverId: string, counts: readonly UnreadCount[], touches: ReadonlyMap<string, Touch>,
): UnreadState {
  const next = setServerUnread(state, serverId, counts);
  const channels = { ...next[serverId] };
  for (const [channelId, touch] of touches) {
    const local = state[serverId]?.[channelId];
    if (!local) continue;
    if (touch.read) channels[channelId] = local;
    else if (touch.created) {
      const server = channels[channelId] ?? { unread: 0, mentions: 0 };
      channels[channelId] = { unread: Math.max(local.unread, server.unread), mentions: Math.max(local.mentions, server.mentions) };
    }
  }
  return { ...next, [serverId]: channels };
}

export interface CreatedContext {
  userId: string;
  /** Canal que el usuario está mirando ahora (pestaña visible); sus mensajes no cuentan. */
  viewing: { serverId: string; channelId: string } | null;
}

/** Evento MessageCreated: suma al canal si no es propio ni está abierto a la vista. */
export function applyMessageCreated(state: UnreadState, serverId: string, message: Message, ctx: CreatedContext): UnreadState {
  if (message.deleted || message.author.id === ctx.userId) return state;
  if (ctx.viewing?.serverId === serverId && ctx.viewing.channelId === message.channelId) return state;
  const channels = state[serverId] ?? {};
  const current = channels[message.channelId] ?? { unread: 0, mentions: 0 };
  const mentioned = message.mentions.includes(ctx.userId);
  return {
    ...state,
    [serverId]: {
      ...channels,
      [message.channelId]: { unread: current.unread + 1, mentions: current.mentions + (mentioned ? 1 : 0) },
    },
  };
}

export function clearChannel(state: UnreadState, serverId: string, channelId: string): UnreadState {
  const current = state[serverId]?.[channelId];
  if (!current || (current.unread === 0 && current.mentions === 0)) return state;
  return { ...state, [serverId]: { ...state[serverId], [channelId]: { unread: 0, mentions: 0 } } };
}

export function removeChannel(state: UnreadState, serverId: string, channelId: string): UnreadState {
  const channels = state[serverId];
  if (!channels || !(channelId in channels)) return state;
  const rest = { ...channels };
  delete rest[channelId];
  return { ...state, [serverId]: rest };
}

export function removeServer(state: UnreadState, serverId: string): UnreadState {
  if (!(serverId in state)) return state;
  const rest = { ...state };
  delete rest[serverId];
  return rest;
}

export function serverTotals(state: UnreadState, serverId: string): ChannelUnread {
  let unread = 0;
  let mentions = 0;
  for (const c of Object.values(state[serverId] ?? {})) {
    unread += c.unread;
    mentions += c.mentions;
  }
  return { unread, mentions };
}

export function allTotals(state: UnreadState): ChannelUnread {
  let unread = 0;
  let mentions = 0;
  for (const serverId of Object.keys(state)) {
    const t = serverTotals(state, serverId);
    unread += t.unread;
    mentions += t.mentions;
  }
  return { unread, mentions };
}

/** La API corta el conteo en 100: más de 99 se muestra como «99+». */
export function formatCount(count: number): string {
  return count > 99 ? "99+" : String(count);
}

export function titleFor(base: string, totals: ChannelUnread): string {
  const count = totals.mentions > 0 ? totals.mentions : totals.unread;
  return count > 0 ? `(${formatCount(count)}) ${base}` : base;
}
