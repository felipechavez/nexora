//! Nexora de escritorio: la ventana carga la web remota y Rust aporta solo lo nativo (push-to-talk global, bandeja,
//! notificaciones, inicio con el sistema, una sola instancia). Ver `desktop/README.md`.

mod commands;
mod origin;
mod ptt;
mod rate_limit;
mod settings;
mod shortcut;
mod state;
mod tray;
mod updater;
mod webview_policy;

use std::{
    sync::{atomic::AtomicBool, Mutex},
    time::Duration,
};

use tauri::{
    webview::NewWindowResponse, AppHandle, Manager, WebviewUrl, WebviewWindowBuilder, WindowEvent,
};
use tauri_plugin_autostart::MacosLauncher;
use tauri_plugin_notification::NotificationExt;

use origin::AppOrigin;
use rate_limit::RateLimiter;
use state::{lock, AppState};
use webview_policy::Navigation;

pub const MAIN_WINDOW: &str = "main";
/// Origen con el que se compiló la aplicación (lo valida y fija `build.rs`).
const APP_ORIGIN: &str = env!("NEXORA_APP_ORIGIN");
/// Notificaciones nativas que la web puede pedir por minuto (el resto se rechaza).
const NOTIFY_PER_MINUTE: usize = 20;
/// Argumento con el que el sistema lanza la aplicación al iniciar sesión: arranca oculta en la bandeja.
const MINIMIZED_ARG: &str = "--minimized";
/// Lo añade el updater al relanzar tras una actualización (siempre la pide el usuario): gana a `--minimized`, que el
/// instalador reenvía si la app había arrancado así (el plugin 2.12 reenvía todos los argumentos del proceso y no permite quitarlos).
pub const SHOW_ARG: &str = "--show";

/// ¿Debe esta ejecución quedarse oculta en la bandeja? Sí con `--minimized`, salvo que también venga `--show`.
fn launches_hidden<S: AsRef<str>>(args: &[S]) -> bool {
    let has = |wanted: &str| args.iter().any(|a| a.as_ref() == wanted);
    has(MINIMIZED_ARG) && !has(SHOW_ARG)
}

/// Muestra la ventana principal y le da el foco.
pub fn show_main_window(app: &AppHandle) {
    if let Some(window) = app.get_webview_window(MAIN_WINDOW) {
        let _ = window.show();
        let _ = window.unminimize();
        let _ = window.set_focus();
    }
}

fn open_in_system_browser(url: &url::Url) {
    if origin::is_openable_externally(url) {
        // Sin plugin ni permiso de IPC: lo invoca solo este código nativo.
        let _ = tauri_plugin_opener::open_url(url.as_str(), None::<&str>);
    }
}

fn create_main_window(app: &AppHandle, origin: AppOrigin, visible: bool) -> tauri::Result<()> {
    let nav_origin = origin.clone();
    let new_window_origin = origin.clone();
    let permission_origin = origin.clone();
    let close_app = app.clone();

    let window =
        WebviewWindowBuilder::new(app, MAIN_WINDOW, WebviewUrl::External(origin.url().clone()))
            .title("Nexora")
            .inner_size(1280.0, 800.0)
            .min_inner_size(900.0, 600.0)
            .visible(visible)
            // Cualquier navegación fuera del origen de la aplicación se cancela aquí y se abre en el navegador del sistema.
            // Las conexiones de LiveKit (wss) y MinIO (https) son peticiones de la página, no navegaciones.
            .on_navigation(
                move |target| match webview_policy::navigation(&nav_origin, target) {
                    Navigation::Allow => true,
                    Navigation::OpenExternally => {
                        open_in_system_browser(target);
                        false
                    }
                    Navigation::Block => false,
                },
            )
            // Ventanas emergentes (`window.open`, `target=_blank`): nunca se crean; los enlaces web salen al navegador.
            .on_new_window(move |target, _features| {
                if !new_window_origin.contains(&target) {
                    open_in_system_browser(&target);
                }
                NewWindowResponse::Deny
            })
            .on_permission_request(move |webview, kind| {
                webview_policy::permission(&permission_origin, webview.url().ok().as_ref(), kind)
            })
            .build()?;

    // Cerrar la ventana la oculta a la bandeja; se sale con «Salir» del menú del icono.
    window.on_window_event(move |event| {
        if let WindowEvent::CloseRequested { api, .. } = event {
            api.prevent_close();
            if let Some(window) = close_app.get_webview_window(MAIN_WINDOW) {
                let _ = window.hide();
            }
            tell_about_tray_once(&close_app);
        }
    });
    Ok(())
}

/// La primera vez que se cierra la ventana se explica que la aplicación sigue en la bandeja.
fn tell_about_tray_once(app: &AppHandle) {
    let state = app.state::<AppState>();
    let mut stored = lock(&state.settings);
    if stored.close_notice_shown {
        return;
    }
    stored.close_notice_shown = true;
    let _ = settings::save(&state.settings_path, &stored);
    let _ = app
        .notification()
        .builder()
        .title("Nexora sigue en ejecución")
        .body("La aplicación queda en la bandeja del sistema. Para cerrarla del todo, usa «Salir» en el menú de su icono.")
        .show();
}

pub fn run() {
    let origin = AppOrigin::parse(APP_ORIGIN, false).expect("el origen lo validó build.rs");

    let mut builder = tauri::Builder::default()
        // Debe ser el primer plugin: una segunda instancia solo enfoca la primera (salvo si es el arranque automático).
        .plugin(tauri_plugin_single_instance::init(|app, args, _cwd| {
            if !launches_hidden(&args) {
                show_main_window(app);
            }
        }))
        .plugin(tauri_plugin_global_shortcut::Builder::new().build())
        .plugin(tauri_plugin_notification::init())
        .plugin(tauri_plugin_autostart::init(
            MacosLauncher::LaunchAgent,
            Some(vec![MINIMIZED_ARG]),
        ))
        .invoke_handler(tauri::generate_handler![
            commands::get_settings,
            commands::set_settings,
            commands::notify,
            commands::set_tray_state,
            commands::quit_app,
            commands::get_pending_update,
            commands::install_update
        ]);
    // Solo en producción: en desarrollo no hay clave ni servidor de actualizaciones.
    if updater::ENABLED {
        builder = builder.plugin(updater::plugin());
    }
    builder
        .setup(move |app| {
            let handle = app.handle().clone();
            let settings_path = app.path().app_config_dir()?.join("settings.json");
            let stored = settings::load(&settings_path);
            app.manage(AppState {
                settings_path,
                settings: Mutex::new(stored.clone()),
                registered: Mutex::new(None),
                ptt_down: AtomicBool::new(false),
                bridge_ready: AtomicBool::new(false),
                mute_item: Mutex::new(None),
                tray_menu: Mutex::new(None),
                update_item: Mutex::new(None),
                pending_update: Mutex::new(None),
                notify_limit: Mutex::new(RateLimiter::new(
                    NOTIFY_PER_MINUTE,
                    Duration::from_secs(60),
                )),
            });

            // Un clic en una notificación enfoca la ventana.
            let for_click = handle.clone();
            let _ = app
                .notification()
                .on_action(move |_| show_main_window(&for_click));

            tray::build(&handle)?;
            // Un atajo que no se pueda registrar (en uso) no impide arrancar: la web lo ve en `pttActive`.
            let _ = ptt::apply(&handle, &stored);

            let start_hidden = launches_hidden(&std::env::args().collect::<Vec<_>>());
            create_main_window(&handle, origin.clone(), !start_hidden)?;
            if updater::ENABLED {
                updater::spawn_checker(handle);
            }
            Ok(())
        })
        .run(tauri::generate_context!())
        .expect("error al ejecutar Nexora");
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn solo_arranca_oculta_con_minimized_y_sin_show() {
        assert!(!launches_hidden::<&str>(&[]));
        assert!(!launches_hidden(&["nexora.exe"]));
        assert!(launches_hidden(&["nexora.exe", "--minimized"]));
        // Tras actualizar: el instalador reenvía --minimized y el updater añade --show al final.
        assert!(!launches_hidden(&["nexora.exe", "--minimized", "--show"]));
        assert!(!launches_hidden(&["nexora.exe", "--show"]));
    }
}
