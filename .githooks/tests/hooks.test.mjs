// Ejecutar con: node --test .githooks/tests/hooks.test.mjs
// Los valores sensibles se arman por partes para que el escáner no marque este archivo.
import assert from "node:assert/strict";
import { test } from "node:test";
import { checkMessage } from "../lib/commit-message.mjs";
import { isForbiddenFile, scanLine } from "../lib/leak-rules.mjs";

const j = (...parts) => parts.join("");

test("acepta Conventional Commits", () => {
  for (const message of [
    "feat: agregar chat",
    "fix(api): corregir token",
    "feat(web)!: cambiar contrato",
    "chore: configurar hooks\n\nCuerpo del mensaje.",
    "# comentario\n\ndocs: actualizar plan\n# otro comentario",
  ]) assert.equal(checkMessage(message), null, message);
  assert.equal(checkMessage("Merge branch 'dev'", { isMerge: true }), null);
});

test("rechaza cualquier otro mensaje", () => {
  for (const message of [
    "", "agregar chat", "feat agregar chat", "feat:agregar chat", "feat: ", "Feat: agregar chat",
    "feature: agregar chat", "feat(): agregar chat", "feat: título\ncuerpo pegado",
    "Merge branch 'dev'", "fixup! feat: agregar chat",
  ]) assert.notEqual(checkMessage(message), null, message);
  assert.notEqual(checkMessage("agregar chat", { isMerge: true }), null);
});

test("detecta credenciales", () => {
  const cases = [
    [j("-----BEGIN RSA PRIV", "ATE KEY-----")],
    [j("AKIA", "ABCDEFGHIJKLMNOP")],
    [j("ghp_", "a1B2".repeat(9))],
    [j("sk-", "ant-api03-", "a1B2".repeat(10))],
    [j("eyJ", "hbGciOiJIUzI1NiJ9.", "eyJ", "zdWIiOiIxMjM0In0.", "abcdefghijklmnop")],
    [j("const password", ' = "hunter2-real";')],
    [j("const apiKey: string", " = 'k9f8d7s6a5';")],
    [j('"JwtSecret"', ': "una-clave-real-123"'), "appsettings.json"],
    [j('var cs = "Host=db;Pass', 'word=abc123;Database=x"')],
    [j("postgres://nexora:", "abc123@db:5432/x")],
    [j("DB_PASSWORD", "=superclave99"), ".env.example"],
    [j("  LIVEKIT_API_SECRET", ": superclave99"), "infra/docker-compose.yml"],
    [j("  DB_PASSWORD", ": ${DB_PASSWORD:-superclave99}"), "infra/docker-compose.yml"],
    [j("  APIabcdefgh12", ": ", "a1B2".repeat(8)), "infra/livekit.yaml"],
  ];
  for (const [line, path] of cases) assert.notDeepEqual(scanLine(line, path), [], line);
});

test("detecta PII", () => {
  const cases = [
    ["correo electrónico", j("maria.perez", "@", "gmail.com")],
    ["teléfono", j("+56 9 ", "8765 4321")],
    ["teléfono", j("+34", "612345678")],
    ["tarjeta bancaria", j("4539 1488 ", "0343 6467")],
    ["IBAN", j("ES91 2100 0418 ", "4502 0005 1332")],
    ["RUT", j("12.345.", "678-5")],
    ["RUT", j("11111111", "-1")],
    ["RUT", j("10000013", "-K")],
    ["DNI o NIE", j("12345678", "Z")],
    ["SSN", j("123-45", "-6789")],
  ];
  for (const [type, text] of cases) assert.ok(scanLine(`x = "${text}"`).includes(type), `${type}: ${text}`);
});

test("no marca código normal", () => {
  const cases = [
    ["const password = process.env.DB_PASSWORD;"],
    ["var secret = configuration[\"LiveKit:ApiSecret\"];"],
    ["password: z.string().min(8),"],
    ["const ACCESS_TOKEN = 'access_token';"],
    ["<input type=\"password\" autocomplete=\"current-password\" />"],
    ["DB_PASSWORD=", ".env.example"],
    ["DB_PASSWORD=changeme", ".env.example"],
    ["DB_PASSWORD: ${DB_PASSWORD}", "docker-compose.yml"],
    ["DB_PASSWORD: ${DB_PASSWORD:?falta}", "docker-compose.yml"],
    ["postgres://${USER}:${PASS}@db:5432/x"],
    ["usuario@example.com"],
    ["git@github.com:org/repo.git"],
    ["logo@2x.png"],
    ["\"@types/node\": \"^22.0.0\""],
    ["id = 1234567890123456789"],
    ["fecha = 2026-12-04T10:20:30+00:00"],
    ["id: 550e8400-e29b-41d4-a716-446655440000"],
    ["http://localhost:5000/api"],
  ];
  for (const [line, path] of cases) assert.deepEqual(scanLine(line, path), [], line);
});

test("scan-ignore exige un motivo", () => {
  const line = j("soporte", "@", "nexora.com");
  assert.deepEqual(scanLine(`${line} // scan-ignore: correo público`), []);
  assert.notDeepEqual(scanLine(`${line} // scan-ignore:`), []);
});

test("bloquea archivos de credenciales", () => {
  for (const path of [".env", "api/.env.local", "certs/server.key", "a.pfx", "id_rsa", "secrets.json"])
    assert.ok(isForbiddenFile(path), path);
  for (const path of [".env.example", "src/keys.ts", "package.json", "environment.ts"])
    assert.ok(!isForbiddenFile(path), path);
});
