import assert from "node:assert/strict";
import { createHash, generateKeyPairSync, randomBytes, sign } from "node:crypto";
import { test } from "node:test";
import { checkRelease, signedVersion, verifyMinisign } from "./minisign.mjs";

/** Par de claves efímero con el formato de minisign/Tauri (todo en base64 externo, como los archivos .pub y .sig). */
function makeKeys() {
  const { publicKey, privateKey } = generateKeyPairSync("ed25519");
  const raw = publicKey.export({ format: "der", type: "spki" }).subarray(-32);
  const keyId = randomBytes(8);
  const pubText = `untrusted comment: minisign public key: PRUEBA\n${Buffer.concat([Buffer.from("Ed"), keyId, raw]).toString("base64")}\n`;
  return { privateKey, keyId, pubkey: Buffer.from(pubText).toString("base64") };
}

function signData({ privateKey, keyId }, data, version = "1.2.3") {
  const sig = sign(null, createHash("blake2b512").update(data).digest(), privateKey);
  const trusted = `timestamp:1\tfile:x.exe\tversion:${version}`;
  const global = sign(null, Buffer.concat([sig, Buffer.from(trusted)]), privateKey);
  const text = `untrusted comment: signature from tauri secret key\n${Buffer.concat([Buffer.from("ED"), keyId, sig]).toString("base64")}\ntrusted comment: ${trusted}\n${global.toString("base64")}\n`;
  return Buffer.from(text).toString("base64");
}

const data = Buffer.from("contenido de un instalador ficticio");

test("acepta una firma válida y devuelve la versión firmada", () => {
  const keys = makeKeys();
  const signature = signData(keys, data);
  assert.equal(signedVersion(verifyMinisign({ pubkey: keys.pubkey, signature, data })), "1.2.3");
  checkRelease({ pubkey: keys.pubkey, signature, data, version: "1.2.3" });
});

test("rechaza una pubkey que no es la pareja de la clave que firmó", () => {
  const signature = signData(makeKeys(), data);
  assert.throws(() => verifyMinisign({ pubkey: makeKeys().pubkey, signature, data }), /NO corresponde/);
});

test("rechaza un instalador alterado, una firma ajena con el mismo id y una versión distinta", () => {
  const keys = makeKeys();
  const signature = signData(keys, data);
  assert.throws(() => verifyMinisign({ pubkey: keys.pubkey, signature, data: Buffer.from("otro") }), /no es válida/);
  const other = { ...makeKeys(), keyId: keys.keyId };
  assert.throws(() => verifyMinisign({ pubkey: keys.pubkey, signature: signData(other, data), data }), /no es válida/);
  assert.throws(() => checkRelease({ pubkey: keys.pubkey, signature, data, version: "9.9.9" }), /versión firmada/);
});

test("rechaza entradas con formato incorrecto", () => {
  const keys = makeKeys();
  assert.throws(() => verifyMinisign({ pubkey: "", signature: "", data }), /formato/);
  assert.throws(() => verifyMinisign({ pubkey: keys.pubkey, signature: Buffer.from("basura").toString("base64"), data }), /formato/);
});
