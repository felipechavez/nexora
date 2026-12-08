//! Política del webview: navegación, ventanas emergentes y permisos de medios.

use tauri::webview::{PermissionKind, PermissionResponse};
use url::Url;

use crate::origin::AppOrigin;

/// Qué hacer con una navegación del documento principal.
#[derive(Debug, PartialEq, Eq)]
pub enum Navigation {
    /// Dentro del origen de la aplicación: sigue en la ventana.
    Allow,
    /// Fuera del origen y abrible: se cancela aquí y se abre en el navegador del sistema.
    OpenExternally,
    /// Cualquier otra cosa (esquemas locales o propios): se cancela sin más.
    Block,
}

pub fn navigation(app: &AppOrigin, target: &Url) -> Navigation {
    if app.contains(target) {
        Navigation::Allow
    } else if crate::origin::is_openable_externally(target) {
        Navigation::OpenExternally
    } else {
        Navigation::Block
    }
}

/// Permisos de WebView2: micrófono solo si la página que lo pide es la aplicación; todo lo demás se deniega
/// (cámara, geolocalización, notificaciones del navegador, lectura del portapapeles, sensores, MIDI...).
/// La captura de pantalla no pasa por aquí: `getDisplayMedia` la gestiona el selector propio del motor.
pub fn permission(
    app: &AppOrigin,
    current: Option<&Url>,
    kind: PermissionKind,
) -> PermissionResponse {
    let from_app = current.is_some_and(|url| app.contains(url));
    match kind {
        PermissionKind::Microphone if from_app => PermissionResponse::Allow,
        _ => PermissionResponse::Deny,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn app() -> AppOrigin {
        AppOrigin::parse("https://app.example.com", true).unwrap()
    }
    fn url(s: &str) -> Url {
        Url::parse(s).unwrap()
    }

    #[test]
    fn la_navegacion_interna_sigue_y_la_externa_sale_al_navegador() {
        let app = app();
        assert_eq!(
            navigation(&app, &url("https://app.example.com/servers/1")),
            Navigation::Allow
        );
        assert_eq!(
            navigation(&app, &url("https://example.org/")),
            Navigation::OpenExternally
        );
        assert_eq!(
            navigation(&app, &url("http://app.example.com/")),
            Navigation::OpenExternally
        );
        assert_eq!(
            navigation(&app, &url("mailto:usuario@example.com")),
            Navigation::OpenExternally
        );
        assert_eq!(
            navigation(&app, &url("file:///c:/windows/win.ini")),
            Navigation::Block
        );
        assert_eq!(
            navigation(&app, &url("javascript:alert(1)")),
            Navigation::Block
        );
        assert_eq!(navigation(&app, &url("about:blank")), Navigation::Block);
    }

    #[test]
    fn solo_el_microfono_de_la_app_se_concede() {
        let app = app();
        let here = url("https://app.example.com/servers/1");
        let elsewhere = url("https://example.org/");
        assert_eq!(
            permission(&app, Some(&here), PermissionKind::Microphone),
            PermissionResponse::Allow
        );
        assert_eq!(
            permission(&app, Some(&elsewhere), PermissionKind::Microphone),
            PermissionResponse::Deny
        );
        assert_eq!(
            permission(&app, None, PermissionKind::Microphone),
            PermissionResponse::Deny
        );
        for kind in [
            PermissionKind::Camera,
            PermissionKind::Geolocation,
            PermissionKind::Notifications,
            PermissionKind::ClipboardRead,
            PermissionKind::Sensors,
            PermissionKind::Midi,
            PermissionKind::LocalFonts,
            PermissionKind::Other,
        ] {
            assert_eq!(
                permission(&app, Some(&here), kind),
                PermissionResponse::Deny
            );
        }
    }
}
