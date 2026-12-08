//! Registro del atajo global de push-to-talk.

use tauri::{AppHandle, Manager};
use tauri_plugin_global_shortcut::{GlobalShortcutExt, ShortcutState};

use crate::{
    settings::Stored,
    shortcut::parse_ptt_shortcut,
    state::{lock, AppState},
};

/// Deja registrado exactamente el atajo que piden los ajustes (o ninguno). Devuelve si hay un atajo activo.
/// Si el nuevo no se puede registrar (otra aplicación lo tiene), el anterior se conserva y se devuelve el error.
pub fn apply(app: &AppHandle, wanted: &Stored) -> Result<bool, String> {
    let state = app.state::<AppState>();
    let target = if wanted.ptt_enabled {
        Some(parse_ptt_shortcut(&wanted.ptt_shortcut)?)
    } else {
        None
    };
    let mut registered = lock(&state.registered);
    if *registered == target {
        return Ok(target.is_some());
    }
    let shortcuts = app.global_shortcut();
    if let Some(new) = target {
        let handle = app.clone();
        shortcuts
            .on_shortcut(new, move |_app, _shortcut, event| {
                handle
                    .state::<AppState>()
                    .set_ptt(&handle, event.state == ShortcutState::Pressed);
            })
            .map_err(|_| {
                "No se pudo registrar el atajo: puede que otra aplicación lo esté usando."
                    .to_string()
            })?;
    }
    if let Some(old) = registered.take() {
        // Un fallo al soltar el atajo anterior no cambia el resultado: el nuevo ya está en vigor.
        let _ = shortcuts.unregister(old);
        // Si estaba pulsado, la web debe saber que ya no se transmite.
        state.set_ptt(app, false);
    }
    *registered = target;
    Ok(target.is_some())
}
