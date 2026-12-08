import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { channelsApi, readApi } from "../api/client";
import { isDesktop, notify } from "../desktop";
import { ChannelNames, messageNotification, wantsNotification } from "../desktop/notify";
import { desktopSettings, useDesktopSettings } from "../desktop/settingsStore";
import type { Server } from "../api/types";
import { useAuth } from "../auth/AuthContext";
import { useRealtime, useRealtimeEvent } from "../realtime/RealtimeContext";
import {
  allTotals, applyMessageCreated, clearChannel, emptyUnread, reconcileServerUnread, removeChannel, removeServer, titleFor,
  type Touch, type UnreadState,
} from "./unread";

type NotificationPermissionState = NotificationPermission | "unsupported";

interface UnreadValue {
  unread: UnreadState;
  /** Canal que se está mirando (pestaña visible). Sus mensajes no cuentan como no leídos. */
  setViewing: (viewing: { serverId: string; channelId: string } | null) => void;
  /** Marca el canal como leído hasta ese mensaje: lo pone a cero aquí y avisa a la API. */
  markRead: (serverId: string, channelId: string, messageId: string) => void;
  /** Reajusta los contadores del servidor con `GET /unread`. */
  refreshServer: (serverId: string) => void;
  notificationPermission: NotificationPermissionState;
  requestNotifications: () => void;
}

const UnreadContext = createContext<UnreadValue | null>(null);
const REFRESH_DEBOUNCE_MS = 1500;
const channelNames = new ChannelNames((serverId) => channelsApi.list(serverId));

function currentPermission(): NotificationPermissionState {
  return typeof Notification === "undefined" ? "unsupported" : Notification.permission;
}

/** Contadores de no leídos, título de la pestaña y notificaciones de menciones. Va dentro del proveedor de tiempo real. */
export function UnreadProvider({ servers, children }: { servers: Server[]; children: ReactNode }) {
  const { user } = useAuth();
  const { ready } = useRealtime();
  const userId = user?.id ?? "";
  const [unread, setUnread] = useState<UnreadState>(emptyUnread);
  const [permission, setPermission] = useState<NotificationPermissionState>(currentPermission);
  const viewingRef = useRef<{ serverId: string; channelId: string } | null>(null);
  const lastFetch = useRef(new Map<string, number>());
  // Peticiones de /unread en vuelo por servidor, con lo que cambió localmente mientras tanto.
  const inflight = useRef(new Map<string, Map<string, Touch>>());
  const touch = useCallback((serverId: string, channelId: string, kind: keyof Touch) => {
    const touches = inflight.current.get(serverId);
    if (!touches) return;
    touches.set(channelId, { read: false, created: false, ...touches.get(channelId), [kind]: true });
  }, []);
  const baseTitle = useRef(document.title);
  const desktop = useDesktopSettings();
  const desktopRef = useRef(desktop);
  useEffect(() => {
    desktopRef.current = desktop;
  });
  useEffect(() => {
    void desktopSettings.load();
  }, []);
  // Al cerrar sesión (o cambiar de cuenta) se descartan los nombres de canal en caché.
  useEffect(() => () => channelNames.clear(), [userId]);

  const refreshServer = useCallback((serverId: string) => {
    const now = Date.now();
    if (now - (lastFetch.current.get(serverId) ?? -Infinity) < REFRESH_DEBOUNCE_MS) return;
    if (inflight.current.has(serverId)) return;
    lastFetch.current.set(serverId, now);
    const touches = new Map<string, Touch>();
    inflight.current.set(serverId, touches);
    readApi.unread(serverId).then(
      (counts) => {
        inflight.current.delete(serverId);
        setUnread((state) => reconcileServerUnread(state, serverId, counts, touches));
      },
      () => {
        inflight.current.delete(serverId);
      },
    );
  }, []);

  // Al estar listo (la primera vez y tras cada reconexión) y al cambiar los servidores se recargan los contadores.
  const serversKey = servers.map((s) => s.id).join(",");
  useEffect(() => {
    if (!ready) return;
    for (const id of serversKey.split(",").filter(Boolean)) refreshServer(id);
  }, [ready, serversKey, refreshServer]);

  useRealtimeEvent("MessageCreated", ({ serverId, message }) => {
    setUnread((state) => applyMessageCreated(state, serverId, message, { userId, viewing: viewingRef.current }));
    if (message.author.id !== userId) touch(serverId, message.channelId, "created");
    const mentioned = message.mentions.includes(userId) && message.author.id !== userId;
    if (isDesktop()) {
      // Escritorio: notificación nativa si la ventana no tiene el foco (oculta en la bandeja, minimizada o detrás de otra).
      const settings = desktopRef.current;
      if (settings && message.author.id !== userId && !document.hasFocus() && wantsNotification(settings, mentioned)) {
        void channelNames.name(serverId, message.channelId).then((channelName) => {
          const text = messageNotification(settings, { authorName: message.author.displayName, channelName, mentioned });
          if (text) return notify(text.title, text.body);
        }).catch(() => undefined);
      }
      return;
    }
    if (mentioned && document.hidden && currentPermission() === "granted") {
      try {
        // Sin el texto del mensaje y sin sonido.
        new Notification("Nexora", { body: `${message.author.displayName} te ha mencionado`, tag: message.channelId, silent: true });
      } catch {
        // Algunos navegadores solo permiten notificaciones desde un service worker.
      }
    }
  });
  useRealtimeEvent("ChannelDeleted", ({ serverId, channelId }) => setUnread((s) => removeChannel(s, serverId, channelId)));
  useRealtimeEvent("ServerDeleted", ({ serverId }) => setUnread((s) => removeServer(s, serverId)));
  useRealtimeEvent("MemberLeft", ({ serverId, userId: left }) => {
    if (left === userId) setUnread((s) => removeServer(s, serverId));
  });

  useEffect(() => {
    const base = baseTitle.current;
    document.title = titleFor(base, allTotals(unread));
    return () => {
      document.title = base;
    };
  }, [unread]);

  const setViewing = useCallback((viewing: { serverId: string; channelId: string } | null) => {
    viewingRef.current = viewing;
  }, []);

  const markRead = useCallback((serverId: string, channelId: string, messageId: string) => {
    touch(serverId, channelId, "read");
    setUnread((state) => clearChannel(state, serverId, channelId));
    readApi.markRead(serverId, channelId, messageId).catch(() => undefined);
  }, [touch]);

  const requestNotifications = useCallback(() => {
    if (typeof Notification === "undefined") return;
    void Notification.requestPermission().then(setPermission);
  }, []);

  const value = useMemo<UnreadValue>(
    () => ({ unread, setViewing, markRead, refreshServer, notificationPermission: permission, requestNotifications }),
    [unread, setViewing, markRead, refreshServer, permission, requestNotifications],
  );
  return <UnreadContext value={value}>{children}</UnreadContext>;
}

// eslint-disable-next-line react-refresh/only-export-components
export function useUnread(): UnreadValue {
  const value = useContext(UnreadContext);
  if (!value) throw new Error("useUnread debe usarse dentro de UnreadProvider.");
  return value;
}
