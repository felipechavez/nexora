/**
 * Preparación del avatar en el navegador: recorte cuadrado, 256 px y WebP (o PNG si el navegador no lo codifica).
 *
 * La CSP (`img-src 'self' https://…`, sin `blob:` ni `data:`) impide usar `<img src="blob:…">`, así que la imagen se
 * decodifica con `createImageBitmap(file)` y se dibuja en un `canvas`; la vista previa es ese mismo canvas.
 */

export const AVATAR_SIZE = 256;
/** Máximo que admite la API (`AvatarOptions.MaxSizeBytes`). */
export const AVATAR_MAX_BYTES = 512 * 1024;
/** Archivos más grandes se rechazan antes de decodificar: una foto enorme puede agotar la memoria. */
export const SOURCE_MAX_BYTES = 10 * 1024 * 1024;

export class AvatarImageError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "AvatarImageError";
  }
}

/** Motivo por el que el archivo elegido no sirve (antes de decodificarlo), o null si es aceptable. */
export function validateSource(file: { size: number; type: string }): string | null {
  if (!file.type.startsWith("image/")) return "El archivo no es una imagen.";
  if (file.size > SOURCE_MAX_BYTES) return "La imagen es demasiado grande (máximo 10 MB).";
  return null;
}

/** Cuadrado centrado que se recorta de la imagen original. */
export function cropSquare(width: number, height: number): { sx: number; sy: number; side: number } {
  const side = Math.min(width, height);
  return { sx: Math.floor((width - side) / 2), sy: Math.floor((height - side) / 2), side };
}

/** Si el navegador no codifica WebP, `toBlob` devuelve PNG: ambos los admite la API. */
export function pickFormat(encodedType: string): "image/webp" | "image/png" {
  return encodedType === "image/webp" ? "image/webp" : "image/png";
}

/** Calidades de WebP que se prueban, de mejor a peor, hasta caber en el límite de la API. */
const WEBP_QUALITIES = [0.9, 0.75, 0.6, 0.4];

function toBlob(canvas: Pick<HTMLCanvasElement, "toBlob">, type: string, quality?: number): Promise<Blob | null> {
  return new Promise((resolve) => canvas.toBlob(resolve, type, quality));
}

/** Codifica el canvas ya dibujado. Lanza `AvatarImageError` si no se logra un archivo que quepa en el límite. */
export async function encodeAvatar(canvas: Pick<HTMLCanvasElement, "toBlob">): Promise<Blob> {
  for (const quality of WEBP_QUALITIES) {
    const blob = await toBlob(canvas, "image/webp", quality);
    if (!blob) break;
    if (pickFormat(blob.type) === "image/png") {
      // Sin WebP: el navegador ha devuelto PNG (sin calidad variable); es lo que hay.
      if (blob.size <= AVATAR_MAX_BYTES) return blob;
      break;
    }
    if (blob.size <= AVATAR_MAX_BYTES) return blob;
  }
  const png = await toBlob(canvas, "image/png");
  if (png && png.size <= AVATAR_MAX_BYTES) return png;
  throw new AvatarImageError("No se pudo preparar la imagen. Prueba con otra.");
}

/** Dibuja el recorte cuadrado de la imagen en el canvas a 256×256. */
export function drawAvatar(bitmap: Pick<ImageBitmap, "width" | "height">, canvas: HTMLCanvasElement): void {
  canvas.width = AVATAR_SIZE;
  canvas.height = AVATAR_SIZE;
  const context = canvas.getContext("2d");
  if (!context) throw new AvatarImageError("Tu navegador no puede procesar imágenes.");
  const { sx, sy, side } = cropSquare(bitmap.width, bitmap.height);
  context.clearRect(0, 0, AVATAR_SIZE, AVATAR_SIZE);
  context.drawImage(bitmap as ImageBitmap, sx, sy, side, side, 0, 0, AVATAR_SIZE, AVATAR_SIZE);
}

/**
 * Valida, decodifica, recorta y codifica la imagen elegida. Pinta el resultado en `canvas` (la vista previa) y devuelve
 * el archivo que se sube. No hace ninguna petición.
 */
export async function prepareAvatar(file: File, canvas: HTMLCanvasElement): Promise<Blob> {
  const problem = validateSource(file);
  if (problem) throw new AvatarImageError(problem);
  let bitmap: ImageBitmap;
  try {
    bitmap = await createImageBitmap(file);
  } catch {
    throw new AvatarImageError("No se pudo leer la imagen. Usa un PNG, JPEG o WebP.");
  }
  try {
    drawAvatar(bitmap, canvas);
    return await encodeAvatar(canvas);
  } finally {
    bitmap.close();
  }
}
