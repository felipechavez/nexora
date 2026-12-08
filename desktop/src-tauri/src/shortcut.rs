//! Atajo global de push-to-talk: validación y formato.

use std::str::FromStr;

use tauri_plugin_global_shortcut::{Code, Shortcut};

/// Atajo por defecto: Ctrl+Alt+Mayús+Espacio. Un atajo global se registra con el sistema y se lo quita a las demás
/// aplicaciones, así que lleva modificadores (con la barra espaciadora sola no se podría escribir). Se evita Ctrl+Alt+letra
/// (es AltGr+letra y escribe caracteres en muchas distribuciones) y Ctrl+Alt+Espacio, que ya usan otras aplicaciones de
/// escritorio. Con cuatro teclas es poco probable que choque con nada; se cambia en Ajustes.
pub const DEFAULT_PTT_SHORTCUT: &str = "Ctrl+Alt+Shift+Space";

/// Valida el atajo que llega de la interfaz. Exige al menos un modificador, salvo teclas de función (F1–F24), que no
/// escriben nada: una tecla de texto sin modificador dejaría de funcionar en todo el sistema.
pub fn parse_ptt_shortcut(raw: &str) -> Result<Shortcut, String> {
    let raw = raw.trim();
    if raw.is_empty() || raw.len() > 64 {
        return Err("El atajo no es válido.".into());
    }
    let shortcut = Shortcut::from_str(raw).map_err(|_| "El atajo no es válido.".to_string())?;
    if shortcut.mods.is_empty() && !is_function_key(shortcut.key) {
        return Err("El atajo necesita al menos un modificador (Ctrl, Alt, Mayús o Win), salvo las teclas F1 a F24.".into());
    }
    Ok(shortcut)
}

fn is_function_key(code: Code) -> bool {
    use Code::*;
    matches!(
        code,
        F1 | F2
            | F3
            | F4
            | F5
            | F6
            | F7
            | F8
            | F9
            | F10
            | F11
            | F12
            | F13
            | F14
            | F15
            | F16
            | F17
            | F18
            | F19
            | F20
            | F21
            | F22
            | F23
            | F24
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    use tauri_plugin_global_shortcut::Modifiers;

    #[test]
    fn el_atajo_por_defecto_es_valido() {
        let s = parse_ptt_shortcut(DEFAULT_PTT_SHORTCUT).unwrap();
        assert_eq!(s.key, Code::Space);
        assert_eq!(
            s.mods,
            Modifiers::CONTROL | Modifiers::ALT | Modifiers::SHIFT
        );
    }

    #[test]
    fn acepta_los_formatos_que_genera_la_interfaz() {
        // La interfaz usa KeyboardEvent.code (KeyP, Digit1, Space, F5, Numpad1...) con los modificadores por delante.
        for ok in [
            "Ctrl+Shift+KeyP",
            "Ctrl+Alt+Digit1",
            "Alt+Space",
            "Ctrl+Shift+F5",
            "Ctrl+Alt+Numpad1",
            "Shift+Alt+Backquote",
            "Ctrl+Alt+Super+KeyK",
            "Ctrl+Alt+ArrowUp",
            "Ctrl+Alt+Enter",
            "F13",
            "F1",
            "  Ctrl+Alt+Space  ",
        ] {
            assert!(
                parse_ptt_shortcut(ok).is_ok(),
                "debería aceptar {ok:?}: {:?}",
                parse_ptt_shortcut(ok).err()
            );
        }
    }

    #[test]
    fn exige_modificador_salvo_teclas_de_funcion() {
        for bad in ["Space", "KeyA", "Digit1", "Enter", "ArrowUp"] {
            assert!(parse_ptt_shortcut(bad).is_err(), "debería rechazar {bad:?}");
        }
        assert!(parse_ptt_shortcut("F9").is_ok());
        assert!(parse_ptt_shortcut("F24").is_ok());
    }

    #[test]
    fn rechaza_basura() {
        for bad in [
            "",
            "   ",
            "Ctrl+",
            "Ctrl+Alt",
            "Ctrl+Alt+NoExiste",
            "++",
            "Ctrl+Alt+Space+KeyA",
            &"A".repeat(100),
        ] {
            assert!(parse_ptt_shortcut(bad).is_err(), "debería rechazar {bad:?}");
        }
    }
}
