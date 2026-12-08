import { ApiError } from "../api/errors";
import { errorText } from "../hooks";

/** Mensaje de una acción de moderación rechazada (contrato: 400 uno mismo, 403 jerarquía, 404, 409 sin voz, 502 LiveKit). */
export function moderationErrorText(error: unknown): string {
  if (error instanceof ApiError) {
    switch (error.status) {
      case 400: return "No puedes aplicar esa acción sobre ti mismo.";
      case 403: return "No tienes permiso para moderar a este usuario: solo puedes moderar a quien tenga un rol inferior al tuyo.";
      case 404: return "Ese usuario ya no existe o ya no es miembro del servidor.";
      case 409: return "Ese usuario ya no está en un canal de voz.";
      case 502: return "El servidor de voz no ha respondido. Inténtalo de nuevo en unos instantes.";
    }
  }
  return errorText(error);
}
