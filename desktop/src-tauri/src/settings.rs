//! Ajustes de escritorio: un JSON en el directorio de configuración de la aplicación. Sin secretos.

use std::{fs, io, path::Path};

use serde::{Deserialize, Serialize};

use crate::shortcut::DEFAULT_PTT_SHORTCUT;

/// Lo que se guarda en disco. Los campos que falten (versiones anteriores) toman su valor por defecto.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Stored {
    pub ptt_enabled: bool,
    pub ptt_shortcut: String,
    pub notify_mentions: bool,
    pub notify_all: bool,
    /// Ya se explicó que cerrar la ventana la deja en la bandeja. Solo lo escribe la aplicación, no la web.
    pub close_notice_shown: bool,
}

impl Default for Stored {
    fn default() -> Self {
        Self {
            ptt_enabled: false,
            ptt_shortcut: DEFAULT_PTT_SHORTCUT.to_string(),
            notify_mentions: true,
            notify_all: false,
            close_notice_shown: false,
        }
    }
}

/// Lee los ajustes. Un archivo que falta o está corrupto da los valores por defecto (nunca impide arrancar).
pub fn load(path: &Path) -> Stored {
    fs::read_to_string(path)
        .ok()
        .and_then(|text| serde_json::from_str(&text).ok())
        .unwrap_or_default()
}

/// Guarda de forma atómica: se escribe un temporal y se renombra, para no dejar un JSON a medias si el equipo se apaga.
pub fn save(path: &Path, settings: &Stored) -> io::Result<()> {
    if let Some(dir) = path.parent() {
        fs::create_dir_all(dir)?;
    }
    let tmp = path.with_extension("json.tmp");
    fs::write(
        &tmp,
        serde_json::to_vec_pretty(settings).map_err(io::Error::other)?,
    )?;
    fs::rename(&tmp, path)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicU32, Ordering};

    fn temp_file(name: &str) -> std::path::PathBuf {
        static N: AtomicU32 = AtomicU32::new(0);
        let dir = std::env::temp_dir().join(format!(
            "nexora-desktop-test-{}-{}",
            std::process::id(),
            N.fetch_add(1, Ordering::SeqCst)
        ));
        dir.join(name)
    }

    #[test]
    fn sin_archivo_da_los_valores_por_defecto() {
        let s = load(&temp_file("settings.json"));
        assert_eq!(s, Stored::default());
        assert!(!s.ptt_enabled);
        assert!(s.notify_mentions);
        assert!(!s.notify_all);
    }

    #[test]
    fn guardar_y_leer_conserva_los_ajustes() {
        let path = temp_file("settings.json");
        let s = Stored {
            ptt_enabled: true,
            ptt_shortcut: "Ctrl+Shift+KeyP".into(),
            notify_all: true,
            ..Stored::default()
        };
        save(&path, &s).unwrap();
        assert_eq!(load(&path), s);
        fs::remove_dir_all(path.parent().unwrap()).unwrap();
    }

    #[test]
    fn un_archivo_corrupto_o_parcial_no_impide_arrancar() {
        let path = temp_file("settings.json");
        fs::create_dir_all(path.parent().unwrap()).unwrap();
        fs::write(&path, "{ esto no es json").unwrap();
        assert_eq!(load(&path), Stored::default());
        fs::write(&path, r#"{"pttEnabled": true}"#).unwrap();
        let s = load(&path);
        assert!(s.ptt_enabled);
        assert_eq!(s.ptt_shortcut, DEFAULT_PTT_SHORTCUT);
        fs::remove_dir_all(path.parent().unwrap()).unwrap();
    }
}
