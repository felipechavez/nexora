//! Comandos que invoca el puente de la web. Son los únicos permitidos por la capacidad remota.

use std::{sync::atomic::Ordering, time::Instant};

use serde::{Deserialize, Serialize};
use tauri::{AppHandle, Manager, State};
use tauri_plugin_autostart::ManagerExt as AutostartExt;
use tauri_plugin_notification::NotificationExt;

use crate::{
    ptt, settings,
    shortcut::parse_ptt_shortcut,
    state::{lock, AppState},
    tray,
    updater::{self, UpdateInfo},
};

const MAX_TITLE: usize = 100;
const MAX_BODY: usize = 300;

/// Lo que la web ve de los ajustes.
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DesktopSettings {
    ptt_enabled: bool,
    ptt_shortcut: String,
    /// El atajo está registrado de verdad en el sistema (puede no estarlo si otra aplicación lo usa).
    ptt_active: bool,
    notify_mentions: bool,
    notify_all: bool,
    autostart: bool,
}

/// Lo que la web puede cambiar. `deny_unknown_fields`: nada de campos que no existan.
#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct DesktopSettingsInput {
    ptt_enabled: bool,
    ptt_shortcut: String,
    notify_mentions: bool,
    notify_all: bool,
    autostart: bool,
}

fn snapshot(app: &AppHandle) -> DesktopSettings {
    let state = app.state::<AppState>();
    let stored = lock(&state.settings).clone();
    let ptt_active = lock(&state.registered).is_some();
    DesktopSettings {
        ptt_enabled: stored.ptt_enabled,
        ptt_shortcut: stored.ptt_shortcut,
        ptt_active,
        notify_mentions: stored.notify_mentions,
        notify_all: stored.notify_all,
        autostart: app.autolaunch().is_enabled().unwrap_or(false),
    }
}

#[tauri::command]
pub fn get_settings(app: AppHandle, state: State<'_, AppState>) -> DesktopSettings {
    state.bridge_ready.store(true, Ordering::SeqCst);
    snapshot(&app)
}

#[tauri::command]
pub fn set_settings(
    app: AppHandle,
    state: State<'_, AppState>,
    settings: DesktopSettingsInput,
) -> Result<DesktopSettings, String> {
    parse_ptt_shortcut(&settings.ptt_shortcut)?;
    let mut next = lock(&state.settings).clone();
    next.ptt_enabled = settings.ptt_enabled;
    next.ptt_shortcut = settings.ptt_shortcut.trim().to_string();
    next.notify_mentions = settings.notify_mentions;
    next.notify_all = settings.notify_all;

    // Primero lo que puede fallar por causas externas (atajo en uso, registro de Windows); se guarda al final.
    ptt::apply(&app, &next)?;
    let autostart = app.autolaunch();
    if autostart.is_enabled().unwrap_or(false) != settings.autostart {
        let result = if settings.autostart {
            autostart.enable()
        } else {
            autostart.disable()
        };
        result.map_err(|_| "No se pudo cambiar el inicio con el sistema.".to_string())?;
    }
    settings::save(&state.settings_path, &next)
        .map_err(|_| "No se pudieron guardar los ajustes.".to_string())?;
    *lock(&state.settings) = next;
    Ok(snapshot(&app))
}

/// Notificación nativa. La web decide cuándo y con qué texto (nunca el contenido de los mensajes).
#[tauri::command]
pub fn notify(
    app: AppHandle,
    state: State<'_, AppState>,
    title: String,
    body: String,
) -> Result<(), String> {
    if !lock(&state.notify_limit).allow(Instant::now()) {
        return Err("Demasiadas notificaciones seguidas.".into());
    }
    let title = clean(&title, MAX_TITLE);
    let body = clean(&body, MAX_BODY);
    if title.is_empty() {
        return Err("La notificación necesita un título.".into());
    }
    app.notification()
        .builder()
        .title(title)
        .body(body)
        .show()
        .map_err(|_| "No se pudo mostrar la notificación.".to_string())
}

/// Texto plano acotado: sin caracteres de control y con un máximo de caracteres.
fn clean(text: &str, max: usize) -> String {
    text.chars()
        .filter(|c| !c.is_control())
        .take(max)
        .collect::<String>()
        .trim()
        .to_string()
}

#[tauri::command]
pub fn set_tray_state(app: AppHandle, in_call: bool, muted: bool) {
    tray::update_mute(&app, in_call, muted);
}

/// Actualización ya descargada y verificada, si la hay (la web la pide al cargar por si el aviso salió antes de escuchar).
#[tauri::command]
pub fn get_pending_update(app: AppHandle) -> Option<UpdateInfo> {
    updater::pending_info(&app)
}

/// Instala la actualización pendiente y reinicia. Solo actúa si hay una ya verificada; no recibe ninguna URL ni archivo.
#[tauri::command]
pub async fn install_update(app: AppHandle) -> Result<(), String> {
    updater::install_now(&app)
}

#[tauri::command]
pub fn quit_app(app: AppHandle) {
    app.exit(0);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn clean_quita_controles_y_acota() {
        assert_eq!(clean("  hola\u{0}\n mundo ", 100), "hola mundo");
        assert_eq!(clean(&"a".repeat(500), 10).len(), 10);
        assert_eq!(clean("\u{7}\u{1b}", 10), "");
    }

    #[test]
    fn la_entrada_rechaza_campos_desconocidos() {
        let ok = r#"{"pttEnabled":true,"pttShortcut":"Ctrl+Alt+Space","notifyMentions":true,"notifyAll":false,"autostart":false}"#;
        assert!(serde_json::from_str::<DesktopSettingsInput>(ok).is_ok());
        let extra = r#"{"pttEnabled":true,"pttShortcut":"Ctrl+Alt+Space","notifyMentions":true,"notifyAll":false,"autostart":false,"closeNoticeShown":false}"#;
        assert!(serde_json::from_str::<DesktopSettingsInput>(extra).is_err());
    }
}
