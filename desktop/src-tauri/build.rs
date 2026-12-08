//! Valida `NEXORA_APP_URL` y `NEXORA_UPDATER_PUBKEY`, los expone al código y genera la capacidad de IPC limitada al origen.
//!
//! La ventana carga la web remota, así que la capacidad no puede ser un JSON fijo: su `remote.urls` debe ser el origen
//! exacto con el que se compiló la aplicación. Se escribe en `OUT_DIR` (nada generado en el árbol de fuentes).

use std::{env, fs, path::PathBuf};

#[path = "src/origin.rs"]
#[allow(dead_code)]
mod origin;

/// Comandos propios que el puente web puede invocar. Cada uno tiene su permiso `allow-<nombre-con-guiones>`.
const COMMANDS: &[&str] = &[
    "get_settings",
    "set_settings",
    "notify",
    "set_tray_state",
    "quit_app",
    "get_pending_update",
    "install_update",
];

fn main() {
    println!("cargo:rerun-if-env-changed=NEXORA_APP_URL");
    println!("cargo:rerun-if-env-changed=NEXORA_UPDATER_PUBKEY");
    println!("cargo:rerun-if-changed=src/origin.rs");

    let release = env::var("PROFILE").is_ok_and(|p| p == "release");
    let raw = env::var("NEXORA_APP_URL")
        .ok()
        .filter(|v| !v.trim().is_empty());
    let raw = match (raw, release) {
        (Some(raw), _) => raw,
        (None, false) => origin::DEFAULT_DEV_URL.to_string(),
        (None, true) => panic!(
            "Define NEXORA_APP_URL con la URL HTTPS de la web (por ejemplo https://app.example.com) para compilar en producción."
        ),
    };
    let app = origin::AppOrigin::parse(&raw, release).unwrap_or_else(|e| panic!("{e}"));
    println!("cargo:rustc-env=NEXORA_APP_ORIGIN={}", app.as_origin());

    // Clave pública del auto-update: por entorno, nunca versionada. Obligatoria en producción; en desarrollo puede faltar
    // (el updater queda desactivado). El endpoint se deriva del origen, así que clave y origen van siempre juntos.
    let pubkey = env::var("NEXORA_UPDATER_PUBKEY")
        .ok()
        .filter(|v| !v.trim().is_empty());
    let pubkey = match (pubkey, release) {
        (Some(key), _) => origin::validate_updater_pubkey(&key).unwrap_or_else(|e| panic!("{e}")),
        (None, false) => String::new(),
        (None, true) => panic!(
            "Define NEXORA_UPDATER_PUBKEY con el contenido del archivo .pub de `tauri signer generate` para compilar en producción (ver desktop/README.md)."
        ),
    };
    println!("cargo:rustc-env=NEXORA_UPDATER_PUBKEY={pubkey}");
    println!(
        "cargo:rustc-env=NEXORA_UPDATER_ENDPOINT={}",
        app.updater_endpoint()
    );

    // Solo los comandos propios y la escucha de eventos: nada de shell, fs ni http, ni los plugins del lado web.
    let mut permissions: Vec<String> = COMMANDS
        .iter()
        .map(|c| format!("allow-{}", c.replace('_', "-")))
        .collect();
    permissions.extend([
        "core:event:allow-listen".into(),
        "core:event:allow-unlisten".into(),
    ]);
    // En producción la capacidad no vale para las URL locales de la app (`tauri://localhost`, que aquí no se usan). En
    // desarrollo Tauri trata el `devUrl` (el Vite de web/) como local, así que ahí debe seguir activa para que funcione el puente.
    let local = !release;
    let capability = serde_json::json!({
        "identifier": "remote-app",
        "description": "IPC del puente de escritorio, solo para la web de Nexora (origen fijado al compilar).",
        "windows": ["main"],
        "remote": { "urls": [app.capability_pattern()] },
        "local": local,
        "permissions": permissions,
    });
    let dir = PathBuf::from(env::var("OUT_DIR").expect("OUT_DIR")).join("capabilities");
    fs::create_dir_all(&dir).expect("crear el directorio de capacidades");
    fs::write(
        dir.join("remote.json"),
        serde_json::to_string_pretty(&capability).expect("serializar"),
    )
    .expect("escribir la capacidad");
    // El patrón de glob de tauri-build es &'static str: se filtra una sola vez durante la vida de este proceso de compilación.
    let pattern: &'static str = Box::leak(
        format!("{}/*.json", dir.display().to_string().replace('\\', "/")).into_boxed_str(),
    );

    let attributes = tauri_build::Attributes::new()
        .capabilities_path_pattern(pattern)
        .app_manifest(tauri_build::AppManifest::new().commands(COMMANDS));
    tauri_build::try_build(attributes).expect("tauri-build");
}
