import { DisconnectReason } from "livekit-client";
import { ApiError } from "../api/errors";

export const CONNECT_FAILED_TEXT = "No se pudo conectar con el servidor de voz. Comprueba tu red e inténtalo de nuevo.";
export const LISTEN_ONLY_HINT = "Estás en el canal solo escuchando: nadie podrá oírte.";

/** Error al pedir el token de entrada (contrato de `POST .../voice/token`). */
export function joinErrorText(error: unknown): string {
  if (error instanceof ApiError) {
    switch (error.status) {
      case 409: return "La sala de voz está llena. Inténtalo de nuevo cuando salga alguien.";
      case 429: return "Has intentado entrar a la voz demasiadas veces seguidas. Espera un momento e inténtalo de nuevo.";
      case 404: return "El canal de voz ya no existe o ya no eres miembro del servidor.";
      case 400: return "Ese canal no es de voz.";
      case 0: return "No se pudo contactar con el servidor. Comprueba tu red e inténtalo de nuevo.";
      default: return error.message;
    }
  }
  return "No se pudo entrar al canal de voz.";
}

/** Texto para el evento `Disconnected` de la sala (la desconexión no la pidió el usuario). */
export function disconnectText(reason: DisconnectReason | undefined): string {
  switch (reason) {
    case DisconnectReason.DUPLICATE_IDENTITY:
      return "Esta conexión se ha cerrado porque has entrado en la voz desde otra pestaña o dispositivo.";
    case DisconnectReason.PARTICIPANT_REMOVED:
      return "Te han sacado de la sala de voz: un moderador te ha desconectado o te han expulsado del servidor. Si solo te han desconectado, puedes volver a entrar; si te han expulsado o vetado, ya no tienes acceso.";
    case DisconnectReason.ROOM_DELETED:
    case DisconnectReason.ROOM_CLOSED:
      return "La sala de voz se ha cerrado (el canal se ha borrado o se ha cambiado su cifrado).";
    case DisconnectReason.SERVER_SHUTDOWN:
      return "El servidor de voz se está reiniciando. Puedes volver a entrar en unos instantes.";
    default:
      return "Se ha perdido la conexión con el servidor de voz. Comprueba tu red y vuelve a entrar.";
  }
}

/** Error al abrir el micrófono: en cualquier caso se entra solo escuchando. */
export function micErrorText(error: unknown): string {
  const name = error instanceof Error ? error.name : "";
  if (name === "NotAllowedError" || name === "SecurityError") {
    return "No hay permiso para usar el micrófono: estás en el canal solo escuchando. Permítelo en el navegador y pulsa «Activar micrófono».";
  }
  if (name === "NotFoundError" || name === "OverconstrainedError") {
    return "No se ha encontrado ningún micrófono: estás en el canal solo escuchando. Conecta uno y pulsa «Activar micrófono».";
  }
  return "No se pudo abrir el micrófono: estás en el canal solo escuchando. Pulsa «Activar micrófono» para reintentarlo.";
}

export const SERVER_MUTED_TEXT = "Un moderador te ha silenciado: no puedes usar el micrófono hasta que te quite el silencio.";
export const SCREEN_STOPPED_BY_MOD_TEXT = "Un moderador ha detenido tu pantalla compartida.";
