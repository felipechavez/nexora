//! Icono de la bandeja del sistema.

use tauri::{
    menu::{Menu, MenuItem, PredefinedMenuItem},
    tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent},
    AppHandle, Emitter, Manager,
};

use crate::{
    show_main_window,
    state::{lock, AppState},
    MAIN_WINDOW,
};

const OPEN: &str = "open";
const MUTE: &str = "mute";
const QUIT: &str = "quit";
const UPDATE: &str = "update";
const MUTE_LABEL: &str = "Silenciar micro";
const UNMUTE_LABEL: &str = "Activar micro";
/// Si la web no cierra la voz y responde en este tiempo, la aplicación sale igualmente.
const QUIT_GRACE: std::time::Duration = std::time::Duration::from_secs(3);

pub fn build(app: &AppHandle) -> tauri::Result<()> {
    let open = MenuItem::with_id(app, OPEN, "Abrir Nexora", true, None::<&str>)?;
    // Solo tiene sentido dentro de una llamada: la web activa la entrada con `set_tray_state`.
    let mute = MenuItem::with_id(app, MUTE, MUTE_LABEL, false, None::<&str>)?;
    let quit = MenuItem::with_id(app, QUIT, "Salir", true, None::<&str>)?;
    let menu = Menu::with_items(
        app,
        &[&open, &mute, &PredefinedMenuItem::separator(app)?, &quit],
    )?;
    let state = app.state::<AppState>();
    *lock(&state.mute_item) = Some(mute);
    *lock(&state.tray_menu) = Some(menu.clone());

    let mut builder = TrayIconBuilder::with_id("main")
        .tooltip("Nexora")
        .menu(&menu)
        .show_menu_on_left_click(false)
        .on_menu_event(|app, event| match event.id.as_ref() {
            OPEN => show_main_window(app),
            MUTE => {
                let _ = app.emit_to(MAIN_WINDOW, "tray-toggle-mute", ());
            }
            QUIT => request_quit(app),
            UPDATE => crate::updater::request_install(app),
            _ => {}
        })
        .on_tray_icon_event(|tray, event| {
            if let TrayIconEvent::Click {
                button: MouseButton::Left,
                button_state: MouseButtonState::Up,
                ..
            } = event
            {
                show_main_window(tray.app_handle());
            }
        });
    if let Some(icon) = app.default_window_icon() {
        builder = builder.icon(icon.clone());
    }
    builder.build(app)?;
    Ok(())
}

/// Refleja el estado de voz en el menú: sin llamada la entrada se desactiva; en llamada dice qué hará.
pub fn update_mute(app: &AppHandle, in_call: bool, muted: bool) {
    if let Some(item) = lock(&app.state::<AppState>().mute_item).as_ref() {
        let _ = item.set_enabled(in_call);
        let _ = item.set_text(if in_call && muted {
            UNMUTE_LABEL
        } else {
            MUTE_LABEL
        });
    }
}

/// Añade (o actualiza) la entrada «Actualizar a X y reiniciar» justo debajo de «Abrir».
pub fn show_update(app: &AppHandle, version: &str) {
    let state = app.state::<AppState>();
    let label = format!("Actualizar a {version} y reiniciar");
    let mut item = lock(&state.update_item);
    if let Some(item) = item.as_ref() {
        let _ = item.set_text(&label);
        return;
    }
    let Some(menu) = lock(&state.tray_menu).clone() else {
        return;
    };
    if let Ok(entry) = MenuItem::with_id(app, UPDATE, label, true, None::<&str>) {
        if menu.insert(&entry, 1).is_ok() {
            *item = Some(entry);
        }
    }
}

/// «Salir»: se avisa a la web para que cierre la voz con limpieza (se despide de la sala) y ella pide el cierre con
/// `quit_app`. Sin web escuchando, o si no responde a tiempo, se cierra igualmente.
pub fn request_quit(app: &AppHandle) {
    let state = app.state::<AppState>();
    if !state.bridge_ready.load(std::sync::atomic::Ordering::SeqCst)
        || app.emit_to(MAIN_WINDOW, "quit-requested", ()).is_err()
    {
        app.exit(0);
        return;
    }
    let handle = app.clone();
    std::thread::spawn(move || {
        std::thread::sleep(QUIT_GRACE);
        handle.exit(0);
    });
}
