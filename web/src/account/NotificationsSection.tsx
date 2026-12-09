import { useUnread } from "../chat/UnreadContext";

/** Notificaciones del navegador para las menciones con la pestaña oculta. */
export function NotificationsSection() {
  const { notificationPermission, requestNotifications } = useUnread();
  return (
    <section aria-labelledby="notifications-title">
      <h2 id="notifications-title">Notificaciones</h2>
      {notificationPermission === "unsupported" && <p>Tu navegador no admite notificaciones.</p>}
      {notificationPermission === "granted" && <p role="status">Las notificaciones están activadas: te avisaremos de las menciones con la pestaña oculta.</p>}
      {notificationPermission === "denied" && (
        <p role="status">
          Has bloqueado las notificaciones. Para activarlas, permítelas para este sitio en los ajustes de tu navegador.
        </p>
      )}
      {notificationPermission === "default" && (
        <>
          <p>Recibe un aviso cuando te mencionen y la pestaña esté oculta. El aviso no incluye el texto del mensaje.</p>
          <button type="button" onClick={requestNotifications}>Activar notificaciones</button>
        </>
      )}
    </section>
  );
}
