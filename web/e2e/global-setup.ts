import { randomBytes } from "node:crypto";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { loadEnv } from "vite";
import { RUN_FILE, secretoAleatorio } from "./support";

// Mismo origen de API que usa vite.config.ts (variables de entorno, .env y .env.local).
const API = (loadEnv("development", process.cwd(), "VITE_").VITE_API_TARGET || "http://localhost:8080").replace(/\/$/, "");
const BASE_FILE = join(dirname(fileURLToPath(import.meta.url)), ".auth", "base.json");
const AYUDA = "Levanta la API: docker compose -f infra/docker-compose.yml up -d --build";
const AYUDA_LIMITE =
  "La API respondió 429: el límite de peticiones de /api/auth está activo y las E2E necesitan muchas peticiones. " +
  "Para pruebas locales pon RATE_LIMITING_ENABLED=false en infra/.env y reconstruye la API " +
  "(docker compose -f infra/docker-compose.yml up -d --build api). Nunca lo desactives en producción. " +
  "Si solo fue una ráfaga, espera un minuto y repite.";

interface Base {
  email: string;
  password: string;
}

async function json<T>(respuesta: Response): Promise<T> {
  return (await respuesta.json()) as T;
}

async function authPost(ruta: string, cuerpo: unknown): Promise<Response> {
  const respuesta = await fetch(`${API}/api/auth/${ruta}`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(cuerpo),
  });
  if (respuesta.status === 429) throw new Error(AYUDA_LIMITE);
  return respuesta;
}

/** Registra un usuario base sin código: solo es posible con la base de datos vacía (si no, la API responde 403). */
async function crearBase(): Promise<{ base: Base } | { status: number }> {
  const nuevo: Base = { email: `e2e-base-${randomBytes(4).toString("hex")}@example.com`, password: secretoAleatorio() };
  const respuesta = await authPost("register", { email: nuevo.email, displayName: "E2E base", password: nuevo.password, inviteCode: null });
  if (!respuesta.ok) return { status: respuesta.status };
  mkdirSync(dirname(BASE_FILE), { recursive: true });
  writeFileSync(BASE_FILE, JSON.stringify(nuevo));
  return { base: nuevo };
}

function falloCrearBase(status: number): Error {
  if (status === 403) {
    return new Error(
      "La base de datos ya tiene usuarios (HTTP 403) y no hay usuario base para las E2E. Define E2E_BASE_EMAIL y E2E_BASE_PASSWORD " +
        "con un usuario existente, o reinicia la base local: docker compose -f infra/docker-compose.yml down -v && " +
        "docker compose -f infra/docker-compose.yml up -d --build",
    );
  }
  return new Error(`No se pudo crear el usuario base de las E2E: la API respondió HTTP ${status} (no es «la base ya tiene usuarios»; revisa los logs de la API).`);
}

/** Inicia sesión con el usuario base y devuelve el access token. */
async function iniciarSesionBase(): Promise<string> {
  const email = process.env.E2E_BASE_EMAIL;
  const password = process.env.E2E_BASE_PASSWORD;
  const manual = Boolean(email && password);
  let base: Base | null = email && password ? { email, password } : existsSync(BASE_FILE) ? (JSON.parse(readFileSync(BASE_FILE, "utf8")) as Base) : null;

  if (!base) {
    const creado = await crearBase();
    if ("status" in creado) throw falloCrearBase(creado.status);
    base = creado.base;
  }

  let login = await authPost("login", base);
  if (login.status === 401 && !manual) {
    // base.json quedó obsoleto (p. ej. la base se reinició): se intenta crear otro usuario base.
    const regenerado = await crearBase();
    if ("status" in regenerado) {
      throw new Error(
        `Las credenciales de web/e2e/.auth/base.json ya no son válidas (HTTP 401) y no se pudo crear otro usuario base (HTTP ${regenerado.status}` +
          `${regenerado.status === 403 ? ": la base ya tiene usuarios" : ""}). ` +
          "Borra web/e2e/.auth/ y define E2E_BASE_EMAIL y E2E_BASE_PASSWORD con un usuario existente, o reinicia la base con down -v.",
      );
    }
    login = await authPost("login", regenerado.base);
  }
  if (login.status === 401 && manual) {
    throw new Error("E2E_BASE_EMAIL / E2E_BASE_PASSWORD no son válidas para esta API (HTTP 401).");
  }
  if (!login.ok) throw new Error(`No se pudo iniciar sesión con el usuario base de las E2E (HTTP ${login.status}).`);
  return (await json<{ accessToken: string }>(login)).accessToken;
}

export default async function globalSetup(): Promise<void> {
  try {
    const salud = await fetch(`${API}/health`);
    if (!salud.ok) throw new Error(`HTTP ${salud.status}`);
  } catch (e) {
    throw new Error(`La API no responde en ${API}/health (${e instanceof Error ? e.message : String(e)}). ${AYUDA}`, { cause: e });
  }

  // Un único login por ejecución: el resto de pruebas crean sus propios usuarios y servidores.
  const accessToken = await iniciarSesionBase();
  const cabecera = { Authorization: `Bearer ${accessToken}`, "Content-Type": "application/json" };

  const lista = await json<{ id: string }[]>(await fetch(`${API}/api/servers`, { headers: cabecera }));
  let serverId = lista[0]?.id;
  if (!serverId) {
    const creado = await fetch(`${API}/api/servers`, { method: "POST", headers: cabecera, body: JSON.stringify({ name: "Base E2E" }) });
    if (!creado.ok) throw new Error(`No se pudo crear el servidor base (HTTP ${creado.status}).`);
    serverId = (await json<{ id: string }>(creado)).id;
  }

  // Una sola invitación multiuso (caduca en 1 h) por ejecución para registrar a los propietarios de cada prueba.
  const invitacion = await fetch(`${API}/api/servers/${serverId}/invites`, {
    method: "POST",
    headers: cabecera,
    // Caduca en 1 h: no deja una invitación multiuso viva para siempre en la base local.
    body: JSON.stringify({ expiresAt: new Date(Date.now() + 60 * 60 * 1000).toISOString(), maxUses: 500 }),
  });
  if (!invitacion.ok) throw new Error(`No se pudo crear la invitación base (HTTP ${invitacion.status}).`);
  const { code } = await json<{ code: string }>(invitacion);

  mkdirSync(dirname(RUN_FILE), { recursive: true });
  writeFileSync(RUN_FILE, JSON.stringify({ serverId, inviteCode: code }));
}
