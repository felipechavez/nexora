export const MAX_ATTACHMENT_BYTES = 25 * 1024 * 1024;
export const MAX_ATTACHMENTS = 10;

/** Tipos que se pueden mostrar como imagen. SVG y el resto se tratan siempre como descarga. */
const DISPLAYABLE_IMAGE = /^image\/(?:png|jpeg|gif|webp)$/i;

export function isDisplayableImage(contentType: string): boolean {
  return DISPLAYABLE_IMAGE.test(contentType.trim());
}

export function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

export interface FileLike {
  name: string;
  size: number;
}

/** Valida tamaño (1 B a 25 MiB) y cantidad (10 por mensaje, contando los ya elegidos). */
export function validateFiles<T extends FileLike>(files: readonly T[], currentCount: number): { accepted: T[]; errors: string[] } {
  const accepted: T[] = [];
  const errors: string[] = [];
  for (const file of files) {
    if (file.size === 0) errors.push(`«${file.name}» está vacío.`);
    else if (file.size > MAX_ATTACHMENT_BYTES) errors.push(`«${file.name}» supera el máximo de 25 MB.`);
    else if (currentCount + accepted.length >= MAX_ATTACHMENTS) errors.push(`«${file.name}» no se añade: máximo ${MAX_ATTACHMENTS} archivos por mensaje.`);
    else accepted.push(file);
  }
  return { accepted, errors };
}

export class UploadCancelled extends Error {
  constructor() {
    super("Subida cancelada.");
    this.name = "UploadCancelled";
  }
}

/** Sin ningún avance durante este tiempo, la subida se da por colgada. Una subida lenta pero que avanza no se corta. */
export const UPLOAD_IDLE_TIMEOUT_MS = 30_000;

/**
 * PUT del cuerpo crudo a la URL prefirmada, con exactamente las cabeceras indicadas. Usa XHR porque fetch no
 * informa del progreso de subida. Content-Length lo fija el navegador con el tamaño real del archivo.
 * El tiempo de inactividad se reinicia con cada avance, así que no depende del tamaño del archivo.
 */
export function uploadToStorage(
  file: Blob,
  target: { uploadUrl: string; headers: Record<string, string> },
  onProgress: (fraction: number) => void,
  signal: AbortSignal,
  idleTimeoutMs = UPLOAD_IDLE_TIMEOUT_MS,
): Promise<void> {
  return new Promise((resolve, reject) => {
    if (signal.aborted) return reject(new UploadCancelled());
    const xhr = new XMLHttpRequest();
    let timedOut = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const arm = () => {
      clearTimeout(timer);
      timer = setTimeout(() => {
        timedOut = true;
        xhr.abort();
      }, idleTimeoutMs);
    };
    const finish = (settle: () => void) => {
      clearTimeout(timer);
      settle();
    };
    xhr.open("PUT", target.uploadUrl);
    for (const [name, value] of Object.entries(target.headers)) {
      // El navegador gestiona él mismo Content-Length y Host.
      if (/^(content-length|host)$/i.test(name)) continue;
      xhr.setRequestHeader(name, value);
    }
    xhr.upload.onprogress = (event) => {
      arm();
      if (event.lengthComputable) onProgress(event.loaded / event.total);
    };
    xhr.onload = () =>
      finish(() => (xhr.status >= 200 && xhr.status < 300 ? resolve() : reject(new Error("No se pudo subir el archivo."))));
    xhr.onerror = () => finish(() => reject(new Error("No se pudo subir el archivo. Comprueba tu conexión.")));
    xhr.onabort = () =>
      finish(() => reject(timedOut ? new Error("La subida se ha detenido. Inténtalo de nuevo.") : new UploadCancelled()));
    signal.addEventListener("abort", () => xhr.abort(), { once: true });
    arm();
    xhr.send(file);
  });
}

/** Margen: una URL que caduca en menos de esto no se usa. */
export const UPLOAD_URL_MARGIN_MS = 10_000;

/**
 * Pide la URL de subida y la devuelve solo si sigue vigente; si ya caducó (p. ej. el archivo esperó en una cola)
 * pide otra. La URL vive 5 minutos: se sube justo después de pedirla.
 */
export async function prepareUpload<T extends { expiresAt: string }>(
  prepare: () => Promise<T>,
  now: () => number = Date.now,
  attempts = 3,
): Promise<T> {
  for (let i = 1; ; i++) {
    const target = await prepare();
    if (Date.parse(target.expiresAt) - now() > UPLOAD_URL_MARGIN_MS || i >= attempts) return target;
  }
}
