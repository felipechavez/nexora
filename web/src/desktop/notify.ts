import type { DesktopSettings } from "./index";

export type MessageNotification = { title: string; body: string };

interface MessageInfo {
  authorName: string;
  channelName: string | null;
  mentioned: boolean;
}

type NotifySettings = Pick<DesktopSettings, "notifyMentions" | "notifyAll">;

/** ¿Piden los ajustes una notificación para este mensaje? Se decide antes de buscar el nombre del canal. */
export function wantsNotification(settings: NotifySettings, mentioned: boolean): boolean {
  return (mentioned && settings.notifyMentions) || settings.notifyAll;
}

/**
 * Texto de la notificación nativa de un mensaje, o `null` si los ajustes no la piden.
 * Por privacidad nunca lleva el contenido del mensaje: solo quién y dónde.
 */
export function messageNotification(
  settings: NotifySettings,
  message: MessageInfo,
): MessageNotification | null {
  const where = message.channelName ? ` en #${message.channelName}` : "";
  if (message.mentioned && settings.notifyMentions) return { title: "Nexora", body: `${message.authorName} te ha mencionado${where}` };
  if (settings.notifyAll) return { title: "Nexora", body: `${message.authorName} ha escrito${where}` };
  return null;
}

const TTL_MS = 60_000;

/** Nombres de canal por servidor, para no pedir la lista a la API en cada mensaje. */
export class ChannelNames {
  private readonly cache = new Map<string, { at: number; names: Map<string, string> }>();
  /** Peticiones en vuelo por servidor: varios mensajes seguidos comparten una sola. */
  private readonly pending = new Map<string, Promise<Map<string, string>>>();
  /** Sube con `clear()`: una respuesta de una generación anterior no se guarda. */
  private generation = 0;

  constructor(
    private readonly fetchChannels: (serverId: string) => Promise<{ id: string; name: string }[]>,
    private readonly now: () => number = Date.now,
  ) {}

  /** Nombre del canal, o `null` si no se pudo averiguar (la notificación sale igualmente, sin él). */
  async name(serverId: string, channelId: string): Promise<string | null> {
    let entry = this.cache.get(serverId);
    if (!entry || this.now() - entry.at > TTL_MS || !entry.names.has(channelId)) {
      const generation = this.generation;
      try {
        const names = await this.load(serverId);
        entry = { at: this.now(), names };
        if (generation === this.generation) this.cache.set(serverId, entry);
      } catch {
        return entry?.names.get(channelId) ?? null;
      }
    }
    return entry.names.get(channelId) ?? null;
  }

  /** Olvida todo (al cerrar sesión: los nombres de canal son de la cuenta anterior). */
  clear(): void {
    this.generation++;
    this.cache.clear();
    this.pending.clear();
  }

  private load(serverId: string): Promise<Map<string, string>> {
    let request = this.pending.get(serverId);
    if (!request) {
      const started: Promise<Map<string, string>> = this.fetchChannels(serverId)
        .then((channels) => new Map(channels.map((c) => [c.id, c.name] as const)))
        .finally(() => {
          if (this.pending.get(serverId) === started) this.pending.delete(serverId);
        });
      request = started;
      this.pending.set(serverId, request);
    }
    return request;
  }
}
