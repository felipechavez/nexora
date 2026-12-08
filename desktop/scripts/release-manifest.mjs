#!/usr/bin/env node
// Genera `latest.json` (formato estático del updater de Tauri v2) a partir de la salida de `npm run build`.
// Sin dependencias: solo Node. Uso, desde desktop/:
//
//   NEXORA_APP_URL=https://app.example.com NEXORA_UPDATER_PUBKEY=<contenido del .pub> node scripts/release-manifest.mjs [--notes "texto"] [--out carpeta] [--bundle carpeta]
//
// Lee el instalador NSIS y su `.sig` de la carpeta del bundle, comprueba que la versión sea la misma en tauri.conf.json,
// Cargo.toml y package.json, y escribe en `--out` (por defecto, la carpeta del bundle) `latest.json` con la URL pública
// `<NEXORA_APP_URL>/desktop/<instalador>`. Verifica el `.sig` con NEXORA_UPDATER_PUBKEY antes de escribir nada. Después se suben a NEXORA_DESKTOP_DIR del servidor el instalador y latest.json
// (este último al final, para que nadie vea un manifiesto que apunta a un archivo que aún no está). La clave privada no
// interviene: la firma ya la hizo `tauri build` y aquí solo se lee el `.sig` (texto público).

import { readFileSync, writeFileSync, existsSync, mkdirSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { checkRelease } from "./minisign.mjs";

const here = dirname(fileURLToPath(import.meta.url));
const desktopDir = resolve(here, "..");
const PLATFORM = "windows-x86_64";
const SEMVER = /^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$/;

/** Versión de `[package]` en un Cargo.toml (solo esa sección). */
export function cargoVersion(toml) {
  const section = /\[package\]([\s\S]*?)(?:\n\[|$)/.exec(toml);
  const match = section && /^version\s*=\s*"([^"]+)"/m.exec(section[1]);
  if (!match) throw new Error("No se encontró la versión en Cargo.toml.");
  return match[1];
}

/** Las tres versiones deben coincidir; si no, el instalador y el manifiesto no se corresponderían. */
export function coherentVersion({ tauri, cargo, npm }) {
  if (tauri !== cargo || tauri !== npm) {
    throw new Error(`Las versiones no coinciden: tauri.conf.json=${tauri}, Cargo.toml=${cargo}, package.json=${npm}.`);
  }
  if (!SEMVER.test(tauri)) throw new Error(`La versión «${tauri}» no es semver.`);
  return tauri;
}

/** Origen HTTPS de la web, sin barra final ni ruta. */
export function appOrigin(raw) {
  let url;
  try {
    url = new URL(String(raw ?? "").trim());
  } catch {
    throw new Error("Define NEXORA_APP_URL con la URL HTTPS de la web (por ejemplo https://app.example.com).");
  }
  if (url.protocol !== "https:") throw new Error("NEXORA_APP_URL debe ser HTTPS: el updater no acepta otro transporte en producción.");
  if (url.pathname !== "/" || url.search || url.hash || url.username || url.password) {
    throw new Error("NEXORA_APP_URL debe ser solo el origen (sin ruta, consulta, fragmento ni credenciales).");
  }
  return url.origin;
}

/** Manifiesto estático de Tauri v2: version, notes, pub_date y platforms.<destino>.{signature, url}. */
export function buildManifest({ version, notes, signature, installerName, origin, now = new Date() }) {
  const sig = signature.trim();
  if (!sig) throw new Error("El archivo .sig está vacío.");
  return {
    version,
    notes: notes ?? "",
    pub_date: now.toISOString(),
    platforms: {
      [PLATFORM]: { signature: sig, url: `${origin}/desktop/${encodeURIComponent(installerName)}` },
    },
  };
}

function parseArgs(argv) {
  const options = {};
  for (let i = 0; i < argv.length; i += 2) {
    const key = argv[i];
    const value = argv[i + 1];
    if (!["--notes", "--out", "--bundle"].includes(key) || value === undefined) {
      throw new Error("Uso: node scripts/release-manifest.mjs [--notes texto] [--out carpeta] [--bundle carpeta]");
    }
    options[key.slice(2)] = value;
  }
  return options;
}

function main() {
  const options = parseArgs(process.argv.slice(2));
  const version = coherentVersion({
    tauri: JSON.parse(readFileSync(join(desktopDir, "src-tauri", "tauri.conf.json"), "utf8")).version,
    cargo: cargoVersion(readFileSync(join(desktopDir, "src-tauri", "Cargo.toml"), "utf8")),
    npm: JSON.parse(readFileSync(join(desktopDir, "package.json"), "utf8")).version,
  });
  const origin = appOrigin(process.env.NEXORA_APP_URL);
  const bundle = resolve(options.bundle ?? join(desktopDir, "src-tauri", "target", "release", "bundle", "nsis"));
  const installerName = `Nexora_${version}_x64-setup.exe`;
  const installer = join(bundle, installerName);
  const sigFile = `${installer}.sig`;
  for (const file of [installer, sigFile]) {
    if (!existsSync(file)) {
      throw new Error(`Falta ${file}. Compila antes con TAURI_SIGNING_PRIVATE_KEY definida (npm run build) y revisa que la versión coincida.`);
    }
  }
  const signature = readFileSync(sigFile, "utf8");
  // Antes de publicar: el .sig debe verificarse con la clave pública compilada en la app (si no, nadie podría actualizar).
  const pubkey = process.env.NEXORA_UPDATER_PUBKEY?.trim();
  if (!pubkey) throw new Error("Define NEXORA_UPDATER_PUBKEY (la misma con la que compilaste) para verificar la firma antes de publicar.");
  checkRelease({ pubkey, signature, data: readFileSync(installer), version });
  const manifest = buildManifest({ version, notes: options.notes, signature, installerName, origin });
  const out = resolve(options.out ?? bundle);
  mkdirSync(out, { recursive: true });
  const target = join(out, "latest.json");
  writeFileSync(target, `${JSON.stringify(manifest, null, 2)}\n`);
  console.log(`latest.json escrito en ${target}`);
  console.log(`Sube a NEXORA_DESKTOP_DIR: ${installerName} y, al final, latest.json.`);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    main();
  } catch (error) {
    console.error(error instanceof Error ? error.message : error);
    process.exit(1);
  }
}
