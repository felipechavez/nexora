//! Estado compartido de la aplicación.

use std::{
    path::PathBuf,
    sync::{
        atomic::{AtomicBool, Ordering},
        Mutex, MutexGuard, PoisonError,
    },
};

use tauri::{
    menu::{Menu, MenuItem},
    AppHandle, Emitter, Wry,
};
use tauri_plugin_global_shortcut::Shortcut;

use crate::{rate_limit::RateLimiter, settings::Stored, updater::Pending, MAIN_WINDOW};

pub struct AppState {
    pub settings_path: PathBuf,
    pub settings: Mutex<Stored>,
    /// Atajo de push-to-talk registrado ahora mismo en el sistema.
    pub registered: Mutex<Option<Shortcut>>,
    /// El atajo está pulsado (se filtran las repeticiones del teclado y las liberaciones sueltas).
    pub ptt_down: AtomicBool,
    /// La web ya pidió los ajustes: hay alguien escuchando los eventos del puente.
    pub bridge_ready: AtomicBool,
    /// Entrada «Silenciar/Activar micro» del menú de la bandeja.
    pub mute_item: Mutex<Option<MenuItem<Wry>>>,
    /// Menú de la bandeja (para añadirle la entrada de actualización cuando haya una).
    pub tray_menu: Mutex<Option<Menu<Wry>>>,
    /// Entrada «Actualizar a X y reiniciar», creada al detectar una actualización.
    pub update_item: Mutex<Option<MenuItem<Wry>>>,
    /// Actualización ya descargada y con la firma verificada, a la espera de instalarse.
    pub pending_update: Mutex<Option<Pending>>,
    /// Límite de notificaciones nativas que puede pedir la web.
    pub notify_limit: Mutex<RateLimiter>,
}

pub fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

impl AppState {
    /// Anota el estado del atajo y avisa a la web solo si cambió.
    pub fn set_ptt(&self, app: &AppHandle, pressed: bool) {
        if self.ptt_down.swap(pressed, Ordering::SeqCst) != pressed {
            let _ = app.emit_to(MAIN_WINDOW, "ptt", PttPayload { pressed });
        }
    }
}

#[derive(Clone, serde::Serialize)]
pub struct PttPayload {
    pub pressed: bool,
}
