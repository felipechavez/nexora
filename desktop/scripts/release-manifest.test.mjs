import assert from "node:assert/strict";
import { test } from "node:test";
import { appOrigin, buildManifest, cargoVersion, coherentVersion } from "./release-manifest.mjs";

test("lee la versión de [package] y no la de otras secciones", () => {
  const toml = '[package]\nname = "x"\nversion = "1.2.3"\n\n[dependencies]\nfoo = { version = "9.9.9" }\n';
  assert.equal(cargoVersion(toml), "1.2.3");
  assert.throws(() => cargoVersion('[dependencies]\nversion = "1.0.0"\n'));
});

test("exige que las tres versiones coincidan y sean semver", () => {
  assert.equal(coherentVersion({ tauri: "0.2.0", cargo: "0.2.0", npm: "0.2.0" }), "0.2.0");
  assert.throws(() => coherentVersion({ tauri: "0.2.0", cargo: "0.1.0", npm: "0.2.0" }), /no coinciden/);
  assert.throws(() => coherentVersion({ tauri: "2", cargo: "2", npm: "2" }), /semver/);
});

test("el origen debe ser HTTPS y sin ruta", () => {
  assert.equal(appOrigin("https://app.example.com/"), "https://app.example.com");
  assert.equal(appOrigin(" https://app.example.com:8443 "), "https://app.example.com:8443");
  for (const bad of [undefined, "", "app.example.com", "http://app.example.com", "https://app.example.com/app", "https://usuario:changeme@app.example.com"]) {
    assert.throws(() => appOrigin(bad), undefined, String(bad));
  }
});

test("genera el manifiesto estático de Tauri v2", () => {
  const manifest = buildManifest({
    version: "0.2.0",
    notes: "Correcciones",
    signature: "  ZmlybWEtZmljdGljaWE=\n",
    installerName: "Nexora_0.2.0_x64-setup.exe",
    origin: "https://app.example.com",
    now: new Date("2026-01-02T03:04:05Z"),
  });
  assert.deepEqual(manifest, {
    version: "0.2.0",
    notes: "Correcciones",
    pub_date: "2026-01-02T03:04:05.000Z",
    platforms: {
      "windows-x86_64": { signature: "ZmlybWEtZmljdGljaWE=", url: "https://app.example.com/desktop/Nexora_0.2.0_x64-setup.exe" },
    },
  });
  assert.throws(() => buildManifest({ version: "0.2.0", signature: " \n", installerName: "x.exe", origin: "https://a.example.com" }), /vacío/);
});
