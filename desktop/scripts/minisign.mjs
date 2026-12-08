// Verificación de firmas minisign (formato de `tauri signer`) con node:crypto, sin dependencias.
// Sirve para comprobar, antes de publicar, que el `.sig` del instalador corresponde a la clave pública que se compiló en la
// app: con claves cruzadas el build sale bien, pero ninguna instalación aceptaría la actualización y el fallo sería invisible.

import { createHash, createPublicKey, verify } from "node:crypto";

const SPKI_ED25519_PREFIX = Buffer.from("302a300506032b6570032100", "hex");

/** Decodifica el base64 externo de Tauri y devuelve [comentario, línea base64, ...] sin líneas vacías. */
function lines(base64, what) {
  const text = Buffer.from(String(base64).trim(), "base64").toString("utf8");
  const parts = text.split("\n").map((l) => l.trim()).filter(Boolean);
  if (!parts[0]?.startsWith("untrusted comment:") || parts.length < 2) throw new Error(`${what} no tiene el formato de minisign.`);
  return parts;
}

/**
 * Comprueba que `signature` (contenido del `.sig`) firma `data` con la clave `pubkey` (contenido del `.pub`).
 * Devuelve el comentario firmado (`trusted comment`). Lanza un Error con un mensaje claro si no coincide.
 */
export function verifyMinisign({ pubkey, signature, data }) {
  const pub = lines(pubkey, "NEXORA_UPDATER_PUBKEY");
  const sig = lines(signature, "El archivo .sig");
  if (sig.length < 4 || !sig[2].startsWith("trusted comment:")) throw new Error("El archivo .sig no trae el comentario firmado.");
  const pk = Buffer.from(pub[1], "base64");
  const sg = Buffer.from(sig[1], "base64");
  if (pk.length !== 42 || sg.length !== 74) throw new Error("La clave pública o la firma tienen un tamaño inválido.");
  if (sg.toString("latin1", 0, 2) !== "ED") throw new Error("Algoritmo de firma no admitido (se esperaba minisign prehash «ED»).");
  if (!pk.subarray(2, 10).equals(sg.subarray(2, 10))) {
    throw new Error("La firma NO corresponde a NEXORA_UPDATER_PUBKEY (distinto identificador de clave): ¿mezclaste claves? Las instalaciones no podrían actualizarse.");
  }
  const key = createPublicKey({ key: Buffer.concat([SPKI_ED25519_PREFIX, pk.subarray(10)]), format: "der", type: "spki" });
  const digest = createHash("blake2b512").update(data).digest();
  if (!verify(null, digest, key, sg.subarray(10))) {
    throw new Error("La firma del instalador no es válida para NEXORA_UPDATER_PUBKEY (¿instalador modificado o firmado con otra clave?).");
  }
  const trusted = sig[2].slice("trusted comment:".length).trim();
  const global = Buffer.from(sig[3], "base64");
  if (!verify(null, Buffer.concat([sg.subarray(10), Buffer.from(trusted)]), key, global)) {
    throw new Error("La firma del comentario del .sig no es válida.");
  }
  return trusted;
}

/** Versión que consta en el comentario firmado (`version:x.y.z`), o null. */
export function signedVersion(trustedComment) {
  return trustedComment.split("\t").find((f) => f.startsWith("version:"))?.slice("version:".length) ?? null;
}

/** Verifica instalador + `.sig` + pubkey y que la versión firmada sea la esperada. */
export function checkRelease({ pubkey, signature, data, version }) {
  const signed = signedVersion(verifyMinisign({ pubkey, signature, data }));
  if (signed !== version) {
    throw new Error(`La versión firmada (${signed ?? "ninguna"}) no es la del instalador (${version}); con requireSignedVersion el updater la rechazaría.`);
  }
}
