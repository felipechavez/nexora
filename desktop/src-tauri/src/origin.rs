//! Origen de la aplicación web que carga la ventana. Se fija al compilar con `NEXORA_APP_URL` y lo comparten
//! `build.rs` (valida la variable y genera la capacidad de IPC) y el código de la aplicación (navegación y permisos).

use url::{Host, Url};

/// Web de desarrollo: el servidor de Vite de `web/` (`npm run dev`). Solo se usa en compilaciones de depuración.
#[allow(dead_code)] // lo usa build.rs
pub const DEFAULT_DEV_URL: &str = "http://localhost:5173";

/// Ruta del manifiesto del auto-update en el servidor (Caddy sirve `/desktop/*`; ver `infra/Caddyfile`).
#[allow(dead_code)] // lo usa build.rs
pub const UPDATER_PATH: &str = "/desktop/latest.json";

/// Decodifica base64 estándar (con o sin relleno). Solo para la comprobación de la clave pública, sin dependencias.
#[allow(dead_code)] // lo usa build.rs
fn decode_base64(text: &str) -> Option<Vec<u8>> {
    let (mut out, mut acc, mut bits) = (Vec::new(), 0u32, 0u32);
    for b in text.trim_end_matches('=').bytes() {
        let v = match b {
            b'A'..=b'Z' => b - b'A',
            b'a'..=b'z' => b - b'a' + 26,
            b'0'..=b'9' => b - b'0' + 52,
            b'+' => 62,
            b'/' => 63,
            _ => return None,
        };
        acc = (acc << 6) | u32::from(v);
        bits += 6;
        if bits >= 8 {
            bits -= 8;
            out.push((acc >> bits) as u8);
            acc &= (1 << bits) - 1;
        }
    }
    Some(out)
}

/// Comprobación superficial de `NEXORA_UPDATER_PUBKEY` (el contenido de `<clave>.pub`, una línea en base64 que decodifica
/// a un archivo de minisign): evita compilar con un valor vacío o con la clave **privada** pegada por error. La firma real
/// la verifica el updater al descargar.
#[allow(dead_code)] // lo usa build.rs
pub fn validate_updater_pubkey(raw: &str) -> Result<String, String> {
    let key = raw.trim();
    let decoded = decode_base64(key)
        .and_then(|b| String::from_utf8(b).ok())
        .filter(|_| key.len() >= 60);
    let Some(text) = decoded else {
        return Err("NEXORA_UPDATER_PUBKEY debe ser el contenido del archivo .pub de `tauri signer generate` (base64 en una línea)".into());
    };
    let first = text.lines().next().unwrap_or_default();
    if first.contains("secret key") {
        return Err(
            "NEXORA_UPDATER_PUBKEY contiene una clave PRIVADA: usa solo el archivo .pub".into(),
        );
    }
    if !first.starts_with("untrusted comment:") || !first.contains("public key") {
        return Err("NEXORA_UPDATER_PUBKEY no parece una clave pública de minisign/Tauri (¿has pegado otra cosa?)".into());
    }
    Ok(key.to_string())
}

/// Origen exacto (esquema, host y puerto) de la web de Nexora.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AppOrigin {
    url: Url,
}

impl AppOrigin {
    /// Valida la URL de la aplicación. Debe ser solo un origen: nada de ruta, consulta, fragmento ni credenciales.
    /// En compilaciones de producción (`release`) exige HTTPS; en depuración admite HTTP únicamente en bucle local.
    pub fn parse(raw: &str, release: bool) -> Result<Self, String> {
        let url = Url::parse(raw.trim())
            .map_err(|e| format!("NEXORA_APP_URL no es una URL válida: {e}"))?;
        let host = url.host().ok_or("NEXORA_APP_URL necesita un host")?;
        if matches!(host, Host::Ipv6(_)) {
            return Err("NEXORA_APP_URL no admite direcciones IPv6".into());
        }
        match url.scheme() {
            "https" => {}
            "http" if release => {
                return Err("las compilaciones de producción exigen HTTPS en NEXORA_APP_URL".into())
            }
            "http" if is_loopback(&host) => {}
            "http" => {
                return Err("HTTP solo se admite en localhost o 127.0.0.1 (depuración)".into())
            }
            other => return Err(format!("esquema no admitido en NEXORA_APP_URL: {other}")),
        }
        if !url.username().is_empty() || url.password().is_some() {
            return Err("NEXORA_APP_URL no puede llevar credenciales".into());
        }
        if url.path() != "/" || url.query().is_some() || url.fragment().is_some() {
            return Err(
                "NEXORA_APP_URL debe ser solo el origen (sin ruta, consulta ni fragmento)".into(),
            );
        }
        Ok(Self { url })
    }

    /// `esquema://host[:puerto]`, sin barra final.
    #[allow(dead_code)] // lo usa build.rs
    pub fn as_origin(&self) -> String {
        self.url.origin().ascii_serialization()
    }

    /// Dirección del `latest.json` del auto-update: siempre en el mismo origen que la web.
    #[allow(dead_code)] // lo usa build.rs
    pub fn updater_endpoint(&self) -> String {
        format!("{}{UPDATER_PATH}", self.as_origin())
    }

    /// URL que carga la ventana principal.
    pub fn url(&self) -> &Url {
        &self.url
    }

    /// Patrón de URL de la capacidad de IPC (`remote.urls`): todo el origen y nada más.
    #[allow(dead_code)] // lo usa build.rs
    pub fn capability_pattern(&self) -> String {
        format!("{}/*", self.as_origin())
    }

    /// ¿Pertenece la URL a este origen exacto?
    pub fn contains(&self, candidate: &Url) -> bool {
        candidate.origin() == self.url.origin()
    }
}

fn is_loopback(host: &Host<&str>) -> bool {
    match host {
        Host::Domain(name) => name.eq_ignore_ascii_case("localhost"),
        Host::Ipv4(ip) => ip.is_loopback(),
        Host::Ipv6(_) => false,
    }
}

/// Lo que se puede abrir en el navegador del sistema: solo enlaces web y de correo, nunca esquemas locales o propios.
pub fn is_openable_externally(url: &Url) -> bool {
    matches!(url.scheme(), "http" | "https" | "mailto")
}

#[cfg(test)]
mod tests {
    use super::*;

    fn url(s: &str) -> Url {
        Url::parse(s).unwrap()
    }

    #[test]
    fn acepta_https_y_normaliza() {
        let o = AppOrigin::parse(" https://app.example.com ", true).unwrap();
        assert_eq!(o.as_origin(), "https://app.example.com");
        assert_eq!(o.capability_pattern(), "https://app.example.com/*");
        let o = AppOrigin::parse("https://app.example.com:443/", true).unwrap();
        assert_eq!(o.as_origin(), "https://app.example.com");
        let o = AppOrigin::parse("https://app.example.com:8443", true).unwrap();
        assert_eq!(o.capability_pattern(), "https://app.example.com:8443/*");
    }

    #[test]
    fn el_endpoint_del_updater_cuelga_del_origen() {
        let o = AppOrigin::parse("https://app.example.com:8443", true).unwrap();
        assert_eq!(
            o.updater_endpoint(),
            "https://app.example.com:8443/desktop/latest.json"
        );
    }

    #[test]
    fn valida_la_clave_publica_del_updater() {
        // «untrusted comment: minisign public key» + una línea de clave ficticia, en base64.
        let ok = "dW50cnVzdGVkIGNvbW1lbnQ6IG1pbmlzaWduIHB1YmxpYyBrZXkKUldUZmFsc2FGaWN0aWNpYUZpY3RpY2lhRmljdGljaWE=";
        assert_eq!(
            validate_updater_pubkey(&format!(
                " {ok}
"
            ))
            .unwrap(),
            ok
        );
        assert!(validate_updater_pubkey("").is_err());
        assert!(validate_updater_pubkey(
            "clave con espacios y sin base64 valido de ninguna manera"
        )
        .is_err());
        assert!(validate_updater_pubkey(&"A".repeat(100)).is_err());
        let secret = "dW50cnVzdGVkIGNvbW1lbnQ6IHJzaWduIGVuY3J5cHRlZCBzZWNyZXQga2V5ClJXUlRZMEl5ZmFsc2FGaWN0aWNpYUZpY3RpY2lh"; // scan-ignore: clave privada ficticia de prueba
        assert!(validate_updater_pubkey(secret)
            .unwrap_err()
            .contains("PRIVADA"));
    }

    #[test]
    fn http_solo_en_bucle_local_y_en_depuracion() {
        assert!(AppOrigin::parse("http://localhost:5173", false).is_ok());
        assert!(AppOrigin::parse("http://127.0.0.1:5173", false).is_ok());
        assert!(AppOrigin::parse("http://app.example.com", false).is_err());
        assert!(AppOrigin::parse("http://localhost:5173", true).is_err());
    }

    #[test]
    fn rechaza_lo_que_no_es_un_origen() {
        for bad in [
            "",
            "app.example.com",
            "ftp://app.example.com",
            "file:///c:/x",
            "https://app.example.com/app",
            "https://app.example.com/?a=1",
            "https://app.example.com/#x",
            "https://[::1]",
        ] {
            assert!(
                AppOrigin::parse(bad, false).is_err(),
                "debería rechazar {bad:?}"
            );
        }
    }

    #[test]
    fn el_origen_se_compara_de_forma_exacta() {
        let o = AppOrigin::parse("https://app.example.com", true).unwrap();
        assert!(o.contains(&url("https://app.example.com/servers/1/channels/2")));
        assert!(o.contains(&url("https://app.example.com:443/login")));
        assert!(!o.contains(&url("http://app.example.com/")));
        assert!(!o.contains(&url("https://app.example.com:8443/")));
        assert!(!o.contains(&url("https://app.example.com.evil.test/")));
        assert!(!o.contains(&url("https://evil.test/https://app.example.com/")));
        assert!(!o.contains(&url("https://sub.app.example.com/")));
        assert!(!o.contains(&url("about:blank")));
        assert!(!o.contains(&url("data:text/html,hola")));
        assert!(!o.contains(&url("file:///c:/windows/win.ini")));
    }

    #[test]
    fn solo_se_abren_fuera_enlaces_web_y_de_correo() {
        assert!(is_openable_externally(&url("https://example.org/")));
        assert!(is_openable_externally(&url("http://example.org/")));
        assert!(is_openable_externally(&url("mailto:usuario@example.com")));
        assert!(!is_openable_externally(&url(
            "file:///c:/windows/system32/calc.exe"
        )));
        assert!(!is_openable_externally(&url("javascript:alert(1)")));
        assert!(!is_openable_externally(&url("ms-msdt:/id")));
        assert!(!is_openable_externally(&url("data:text/html,hola")));
    }
}
