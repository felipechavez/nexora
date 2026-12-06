import { useEffect, useState } from "react";
import { useRealtimeEvent } from "../realtime/RealtimeContext";
import { addTyping, pruneTyping, removeTyping, typingLabel, type TypingMap } from "./typing";

/** Pestaña visible. */
export function useDocumentVisible(): boolean {
  const [visible, setVisible] = useState(() => document.visibilityState !== "hidden");
  useEffect(() => {
    const update = () => setVisible(document.visibilityState !== "hidden");
    document.addEventListener("visibilitychange", update);
    return () => document.removeEventListener("visibilitychange", update);
  }, []);
  return visible;
}

/** Texto «X está escribiendo…» del canal. Cada aviso caduca a los ~8 s y un mensaje del usuario lo quita. */
export function useTypingLabel(serverId: string, channelId: string): string | null {
  const [typing, setTyping] = useState<TypingMap>({});

  useRealtimeEvent("Typing", (e) => {
    if (e.serverId === serverId && e.channelId === channelId) setTyping((map) => addTyping(map, e.user, Date.now()));
  });
  useRealtimeEvent("MessageCreated", (e) => {
    if (e.message.channelId === channelId) setTyping((map) => removeTyping(map, e.message.author.id));
  });

  const active = Object.keys(typing).length > 0;
  useEffect(() => {
    if (!active) return;
    const timer = setInterval(() => setTyping((map) => pruneTyping(map, Date.now())), 1000);
    return () => clearInterval(timer);
  }, [active]);

  return typingLabel(typing);
}
