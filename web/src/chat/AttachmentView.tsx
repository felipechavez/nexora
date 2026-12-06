import { useCallback, useEffect, useRef, useState, type MouseEvent } from "react";
import { attachmentsApi } from "../api/client";
import type { Attachment } from "../api/types";
import { errorText } from "../hooks";
import { formatSize, isDisplayableImage } from "./attachments";
import { safeHttpUrl } from "./content";

interface Props {
  serverId: string;
  channelId: string;
  attachment: Attachment;
  /** Se llama cuando una miniatura termina de cargar y cambia la altura de la lista. */
  onMediaLoad?: () => void;
}

const MAX_RETRIES = 2;
const EXPIRY_MARGIN_MS = 10_000;

/** Miniatura de una imagen segura (png, jpeg, gif, webp). Pide su URL al montarse y de nuevo si falla o caduca. */
function ImageThumb({ serverId, channelId, attachment, onMediaLoad }: Props) {
  const [target, setTarget] = useState<{ url: string; expiresAt: number } | null>(null);
  const [failed, setFailed] = useState(false);
  const retries = useRef(0);

  const load = useCallback(async (): Promise<string | null> => {
    try {
      const next = await attachmentsApi.download(serverId, channelId, attachment.id);
      // La URL llega de la API, pero solo se usa si es http(s): nunca javascript:, data: ni otros esquemas.
      const url = safeHttpUrl(next.url);
      if (!url) {
        setFailed(true);
        return null;
      }
      setTarget({ url, expiresAt: Date.parse(next.expiresAt) });
      setFailed(false);
      return url;
    } catch {
      setFailed(true);
      return null;
    }
  }, [serverId, channelId, attachment.id]);

  useEffect(() => {
    let active = true;
    attachmentsApi.download(serverId, channelId, attachment.id).then(
      (next) => {
        if (!active) return;
        const url = safeHttpUrl(next.url);
        if (url) setTarget({ url, expiresAt: Date.parse(next.expiresAt) });
        else setFailed(true);
      },
      () => active && setFailed(true),
    );
    return () => {
      active = false;
    };
  }, [serverId, channelId, attachment.id]);

  function onError() {
    if (retries.current < MAX_RETRIES) {
      retries.current += 1;
      void load();
    } else {
      setFailed(true);
    }
  }

  async function open(event: MouseEvent) {
    // Si la URL caducó, se pide otra antes de abrir la imagen.
    if (target && target.expiresAt - Date.now() > EXPIRY_MARGIN_MS) return;
    event.preventDefault();
    const url = await load();
    if (url) window.open(url, "_blank", "noopener,noreferrer");
  }

  if (failed) {
    return (
      <p className="attachment-failed muted">
        No se pudo cargar «{attachment.fileName}».{" "}
        <button type="button" className="link" onClick={() => { retries.current = 0; void load(); }}>Reintentar</button>
      </p>
    );
  }
  if (!target) return <span className="attachment-placeholder muted" role="status">Cargando imagen…</span>;
  return (
    <a href={target.url} target="_blank" rel="noopener noreferrer" onClick={(e) => void open(e)} className="attachment-image">
      <img src={target.url} alt={attachment.fileName} loading="lazy" onLoad={onMediaLoad} onError={onError} />
    </a>
  );
}

/** Enlace de descarga: la URL se pide al hacer clic, porque caduca a los 5 minutos. */
function DownloadLink({ serverId, channelId, attachment }: Props) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function download() {
    setBusy(true);
    setError(null);
    try {
      const target = await attachmentsApi.download(serverId, channelId, attachment.id);
      const url = safeHttpUrl(target.url);
      if (!url) throw new Error("La dirección de descarga no es válida.");
      const link = document.createElement("a");
      link.href = url;
      link.rel = "noopener noreferrer";
      link.download = attachment.fileName;
      document.body.appendChild(link);
      link.click();
      link.remove();
    } catch (e) {
      setError(errorText(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <span className="attachment-file">
      <button type="button" className="link" onClick={() => void download()} disabled={busy}>
        Descargar {attachment.fileName}
      </button>
      <span className="muted"> ({formatSize(attachment.size)})</span>
      {error && <span className="field-error" role="alert"> {error}</span>}
    </span>
  );
}

export function AttachmentView(props: Props) {
  // SVG, HTML y cualquier otro tipo nunca se muestran inline: solo se descargan.
  return isDisplayableImage(props.attachment.contentType) ? <ImageThumb {...props} /> : <DownloadLink {...props} />;
}
