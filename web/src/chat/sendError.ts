import { ApiError } from "../api/errors";
import { errorText } from "../hooks";

export function sendErrorText(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 429) return "Estás enviando mensajes demasiado rápido. Espera unos segundos e inténtalo de nuevo.";
    if (error.status === 0) return "No se pudo conectar con el servidor.";
    return error.field("content") ?? error.field("attachmentIds") ?? error.message;
  }
  return errorText(error);
}

/** Sin respuesta o con un error de pasarela (502, 503, 504): el servidor pudo crear el mensaje igualmente. */
export function isUncertain(error: unknown): boolean {
  return error instanceof ApiError && (error.status === 0 || error.status === 502 || error.status === 503 || error.status === 504);
}
