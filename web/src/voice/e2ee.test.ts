import { createKeyMaterialFromBuffer, deriveKeys } from "livekit-client";
import { describe, expect, it } from "vitest";
import {
  MIN_PASSWORD_LENGTH, createKeyProvider, decryptFailureText, deriveSecret, e2eeSalt, isKeyError, passwordProblem, remoteStatus,
} from "./e2ee";

/** Cifra un texto fijo con la clave final (PBKDF2 propio + HKDF de la librería con la sal del canal): mismo resultado = misma clave. */
async function fingerprint(password: string, channelId: string): Promise<string> {
  const provider = createKeyProvider(channelId);
  const material = await createKeyMaterialFromBuffer(await deriveSecret(channelId, password));
  const { encryptionKey } = await deriveKeys(material, provider.getOptions());
  const encrypted = await crypto.subtle.encrypt({ name: "AES-GCM", iv: new Uint8Array(12) }, encryptionKey, new TextEncoder().encode("prueba"));
  return Buffer.from(encrypted).toString("hex");
}

describe("contraseña del canal", () => {
  it("exige un mínimo y un máximo razonables", () => {
    expect(passwordProblem("")).toMatch(/al menos/);
    expect(passwordProblem("a".repeat(MIN_PASSWORD_LENGTH - 1))).toMatch(/al menos/);
    expect(passwordProblem("a".repeat(MIN_PASSWORD_LENGTH))).toBeNull();
    expect(passwordProblem("a".repeat(500))).toMatch(/no puede superar/);
  });
});

describe("sal por canal", () => {
  it("cada canal tiene su sal y el proveedor la usa para derivar la clave", () => {
    expect(e2eeSalt("c1")).not.toBe(e2eeSalt("c2"));
    expect(createKeyProvider("c1").getOptions().ratchetSalt).toBe(e2eeSalt("c1"));
    // Sin ratchet automático: una contraseña distinta no debe probar claves derivadas.
    expect(createKeyProvider("c1").getOptions().ratchetWindowSize).toBe(0);
  });

  it("setKey(ArrayBuffer) usa HKDF de la librería: el material que entrega la derivación propia es binario", async () => {
    const secret = await deriveSecret("canal-a", "contrasena-ficticia");
    expect(secret.byteLength).toBe(32);
    expect(new Uint8Array(secret)).not.toEqual(new Uint8Array(await deriveSecret("canal-b", "contrasena-ficticia")));
  });

  it("la misma contraseña en dos canales da claves distintas, y en el mismo canal da la misma", async () => {
    const a = await fingerprint("contrasena-ficticia", "canal-a");
    expect(await fingerprint("contrasena-ficticia", "canal-a")).toBe(a);
    expect(await fingerprint("contrasena-ficticia", "canal-b")).not.toBe(a);
    expect(await fingerprint("otra-contrasena-ficticia", "canal-a")).not.toBe(a);
  });
});

describe("errores del worker", () => {
  it("solo los de clave cuentan; los internos no", () => {
    expect(isKeyError(new Error("InvalidKey: Decryption failed"))).toBe(true);
    expect(isKeyError(new Error("MissingKey: key set not found"))).toBe(true);
    expect(isKeyError(new Error("InternalError: no active decrypt transform"))).toBe(false);
    expect(isKeyError(new Error("otra cosa"))).toBe(false);
  });
});

describe("estado de cifrado de un participante", () => {
  const enc = { isEncrypted: true };
  const plain = { isEncrypted: false };
  it("sin pistas no se juzga; con todas cifradas, cifrado; con alguna sin cifrar, sin cifrar", () => {
    expect(remoteStatus([], false)).toBeUndefined();
    expect(remoteStatus([enc, enc], false)).toBe("encrypted");
    expect(remoteStatus([enc, plain], false)).toBe("plain");
  });
  it("un fallo de descifrado manda sobre lo demás", () => {
    expect(remoteStatus([], true)).toBe("failed");
    expect(remoteStatus([enc], true)).toBe("failed");
  });
  it("el aviso nombra a la persona y sugiere la contraseña", () => {
    expect(decryptFailureText("Ana")).toBe("No se puede descifrar a Ana: ¿contraseña distinta?");
  });
});
