import type { Message, MessagePage } from "../api/types";

/** Mensajes de un canal en orden ascendente (el más antiguo primero). `hasMore`: quedan anteriores en el servidor. */
export interface MessageList {
  items: Message[];
  hasMore: boolean;
}

export const emptyList: MessageList = { items: [], hasMore: false };

/** Los ids son Guid v7 en minúsculas: el orden alfabético es el orden de creación (igual que el cursor de la API). */
export function compareIds(a: string, b: string): number {
  const left = a.toLowerCase();
  const right = b.toLowerCase();
  return left < right ? -1 : left > right ? 1 : 0;
}

/** Une por id (lo nuevo sustituye a lo anterior) y ordena de más antiguo a más nuevo. */
export function mergeById(current: readonly Message[], incoming: readonly Message[]): Message[] {
  const byId = new Map<string, Message>();
  for (const message of current) byId.set(message.id, message);
  for (const message of incoming) byId.set(message.id, message);
  return [...byId.values()].sort((a, b) => compareIds(a.id, b.id));
}

/** Mensaje nuevo (respuesta del POST o evento MessageCreated): si ya está, no se duplica. */
export function upsertMessage(list: MessageList, message: Message): MessageList {
  return { ...list, items: mergeById(list.items, [message]) };
}

/** Mensaje editado: solo se actualiza si ya está cargado. */
export function updateMessage(list: MessageList, message: Message): MessageList {
  if (!list.items.some((m) => m.id === message.id)) return list;
  return { ...list, items: mergeById(list.items, [message]) };
}

/** Marca un mensaje como borrado (marcador sin contenido, menciones ni adjuntos). */
export function markDeleted(list: MessageList, messageId: string): MessageList {
  if (!list.items.some((m) => m.id === messageId)) return list;
  return {
    ...list,
    items: list.items.map((m) => (m.id === messageId ? { ...m, deleted: true, content: "", mentions: [], attachments: [] } : m)),
  };
}

/** Página anterior (la API la entrega del más nuevo al más antiguo): se antepone conservando el orden. */
export function applyOlderPage(list: MessageList, page: MessagePage): MessageList {
  return { items: mergeById(list.items, page.items), hasMore: page.hasMore };
}

/**
 * Página más reciente: carga inicial o recarga tras reconectar. Si la lista ya tiene mensajes y la página los
 * alcanza, se fusionan (lo cargado más arriba se conserva). Si hay un hueco entre ambos, manda la página.
 */
export function applyLatestPage(list: MessageList, page: MessagePage): MessageList {
  const pageOldest = page.items.reduce<string | null>((min, m) => (min === null || compareIds(m.id, min) < 0 ? m.id : min), null);
  const listOldest = list.items[0]?.id ?? null;
  const listNewest = list.items.at(-1)?.id ?? null;
  const gap = pageOldest !== null && listNewest !== null && page.hasMore && compareIds(pageOldest, listNewest) > 0;
  if (listNewest === null || gap) return { items: mergeById([], page.items), hasMore: page.hasMore };
  const reachesFurther = pageOldest !== null && listOldest !== null && compareIds(pageOldest, listOldest) < 0;
  return { items: mergeById(list.items, page.items), hasMore: reachesFurther ? page.hasMore : list.hasMore };
}

/** Cambia el nombre de autor en todos los mensajes del usuario (renombrado en vivo). Sin coincidencias, la misma lista. */
export function renameAuthor(list: MessageList, userId: string, displayName: string): MessageList {
  if (!list.items.some((m) => m.author.id === userId && m.author.displayName !== displayName)) return list;
  return {
    ...list,
    items: list.items.map((m) => (m.author.id === userId ? { ...m, author: { ...m.author, displayName } } : m)),
  };
}

export type ListAction =
  | { type: "latest"; page: MessagePage }
  | { type: "older"; page: MessagePage }
  | { type: "created"; message: Message }
  | { type: "updated"; message: Message }
  | { type: "deleted"; messageId: string }
  | { type: "renamed"; userId: string; displayName: string };

export function listReducer(list: MessageList, action: ListAction): MessageList {
  switch (action.type) {
    case "latest": return applyLatestPage(list, action.page);
    case "older": return applyOlderPage(list, action.page);
    case "created": return upsertMessage(list, action.message);
    case "updated": return updateMessage(list, action.message);
    case "deleted": return markDeleted(list, action.messageId);
    case "renamed": return renameAuthor(list, action.userId, action.displayName);
  }
}

/**
 * Busca un mensaje propio con el mismo texto posterior a `afterId` (el último id que se conocía antes de enviar).
 * Se usa antes de reintentar un envío con resultado incierto: la petición pudo llegar al servidor aunque la respuesta
 * no volviera, y reenviarla la duplicaría. Compara ids (Guid v7, ordenados en el tiempo), no relojes.
 */
export function findSentCopy(items: readonly Message[], authorId: string, content: string, afterId: string | null): Message | undefined {
  const wanted = content.trim();
  return items.find(
    (m) => !m.deleted && m.author.id === authorId && m.content === wanted && (afterId === null || compareIds(m.id, afterId) > 0),
  );
}
