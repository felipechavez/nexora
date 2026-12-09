import { Link, NavLink, Outlet } from "react-router-dom";
import { isDesktop } from "../desktop";

const SECTIONS = [
  { to: "account", label: "Mi cuenta", desktopOnly: false },
  { to: "voice", label: "Voz y audio", desktopOnly: false },
  { to: "desktop", label: "Escritorio", desktopOnly: true },
  { to: "notifications", label: "Notificaciones", desktopOnly: false },
  { to: "sessions", label: "Sesiones", desktopOnly: false },
  { to: "danger", label: "Zona de peligro", desktopOnly: false },
];

/** Configuración de usuario: menú de secciones y la sección activa (subrutas de /settings). */
export function UserSettingsPage() {
  const desktop = isDesktop();
  return (
    <main className="settings user-settings">
      <header>
        <Link to="/" className="link">Volver al inicio</Link>
        <h1>Configuración de usuario</h1>
      </header>
      <div className="user-settings-body">
        <nav aria-label="Secciones de configuración" className="user-settings-nav">
          <ul>
            {SECTIONS.filter((s) => desktop || !s.desktopOnly).map((s) => (
              <li key={s.to}><NavLink to={s.to}>{s.label}</NavLink></li>
            ))}
          </ul>
        </nav>
        <div className="user-settings-content"><Outlet /></div>
      </div>
    </main>
  );
}
