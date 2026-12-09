import { useEffect, useRef, useState, type ReactNode } from "react";
import { getAvatarUrl, invalidateAvatar } from "../profile/avatarCache";

/**
 * Avatar decorativo (`aria-hidden`): la imagen del usuario o, si no hay o falla, su inicial.
 * La imagen usa la URL prefirmada https (la CSP no admite `blob:` ni `data:`). `children` va dentro del
 * contenedor (punto de presencia); por eso el contenedor no recorta (sin `overflow: hidden`).
 */
export function Avatar({ userId, avatarId, name, className, children }: {
  userId: string;
  avatarId: string | null | undefined;
  name: string;
  className: string;
  children?: ReactNode;
}) {
  const key = avatarId ? `${userId}:${avatarId}` : null;
  const [resolved, setResolved] = useState<{ key: string; url: string } | null>(null);
  const [broken, setBroken] = useState<string | null>(null);
  const retried = useRef<string | null>(null);
  // Clave vigente mientras el componente está montado (null al desmontar o al cambiar de clave).
  const liveKey = useRef<string | null>(null);

  useEffect(() => {
    liveKey.current = key;
    return () => { liveKey.current = null; };
  }, [key]);

  useEffect(() => {
    if (!avatarId) return;
    let cancelled = false;
    void getAvatarUrl(userId, avatarId).then((url) => {
      if (!cancelled) setResolved(url ? { key: `${userId}:${avatarId}`, url } : null);
    });
    return () => { cancelled = true; };
  }, [userId, avatarId]);

  function failed() {
    if (!avatarId || !key) return;
    if (retried.current === key) {
      setBroken(key);
      return;
    }
    // Primer fallo: la URL pudo caducar. Se invalida la caché y se pide otra una sola vez.
    retried.current = key;
    const previous = resolved?.url;
    invalidateAvatar(userId, avatarId);
    void getAvatarUrl(userId, avatarId).then((url) => {
      if (liveKey.current !== key) return;
      if (url && url !== previous) setResolved({ key, url });
      else setBroken(key);
    });
  }

  const url = key && resolved?.key === key && broken !== key ? resolved.url : null;
  return (
    <span className={className} aria-hidden="true">
      {url ? <img className="avatar-img" src={url} alt="" draggable={false} onError={failed} /> : name.charAt(0).toUpperCase()}
      {children}
    </span>
  );
}
