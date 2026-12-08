#!/usr/bin/env node
// `npm run build`: compila y firma el instalador NSIS con las claves del updater tomadas del entorno (nunca del repositorio).
//
// La CLI de Tauri necesita la clave pública del updater en su configuración para firmar y comprobar el paquete
// (`plugins.updater.pubkey`); como esa clave no se versiona (tauri.conf.json la lleva vacía), se inyecta aquí con
// `--config`, que Tauri fusiona con tauri.conf.json. El resto de variables (NEXORA_APP_URL, NEXORA_UPDATER_PUBKEY y
// TAURI_SIGNING_PRIVATE_KEY[_PASSWORD]) las lee `build.rs` o la CLI directamente del entorno.

import { spawnSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { checkRelease } from "./minisign.mjs";

const missing = [];
if (!process.env.NEXORA_APP_URL?.trim()) missing.push("NEXORA_APP_URL (URL HTTPS de la web, p. ej. https://app.example.com)");
const pubkey = process.env.NEXORA_UPDATER_PUBKEY?.trim();
if (!pubkey) missing.push("NEXORA_UPDATER_PUBKEY (contenido del archivo .pub de `tauri signer generate`)");
if (!process.env.TAURI_SIGNING_PRIVATE_KEY?.trim() && !process.env.TAURI_SIGNING_PRIVATE_KEY_PATH?.trim()) {
  missing.push("TAURI_SIGNING_PRIVATE_KEY (contenido o ruta de la clave privada; y TAURI_SIGNING_PRIVATE_KEY_PASSWORD si tiene contraseña)");
}
if (missing.length > 0) {
  console.error(`Faltan variables de entorno para compilar la versión de producción:\n- ${missing.join("\n- ")}\nVer desktop/README.md (Publicar una versión).`);
  process.exit(1);
}

const cli = createRequire(import.meta.url).resolve("@tauri-apps/cli/tauri.js");
const config = JSON.stringify({ plugins: { updater: { pubkey } } });
const result = spawnSync(process.execPath, [cli, "build", "--config", config, ...process.argv.slice(2)], { stdio: "inherit", env: process.env });
if (result.status !== 0) process.exit(result.status ?? 1);

// Con claves cruzadas (pubkey de una pareja y firma de otra) el build sale bien, pero ninguna instalación podría actualizarse y
// el fallo sería invisible: se comprueba aquí que el .sig generado se verifica con NEXORA_UPDATER_PUBKEY.
const desktop = resolve(dirname(fileURLToPath(import.meta.url)), "..");
try {
  const { version } = JSON.parse(readFileSync(join(desktop, "src-tauri", "tauri.conf.json"), "utf8"));
  const installer = join(desktop, "src-tauri", "target", "release", "bundle", "nsis", `Nexora_${version}_x64-setup.exe`);
  checkRelease({ pubkey, signature: readFileSync(`${installer}.sig`, "utf8"), data: readFileSync(installer), version });
  console.log("Firma del instalador verificada con NEXORA_UPDATER_PUBKEY.");
} catch (error) {
  console.error(`ERROR: el instalador generado no se puede publicar. ${error instanceof Error ? error.message : error}`);
  process.exit(1);
}
