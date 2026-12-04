// Reglas para detectar credenciales y datos personales (PII).

// Excepción para una línea concreta. El motivo es obligatorio.
const IGNORE = /scan-ignore:\s*\S{3,}/;

const FORBIDDEN_FILES = [
  /^\.env(?:\.(?!(?:example|sample|template)$).+)?$/i,
  /\.(?:pem|key|pfx|p12|jks|keystore|ppk)$/i,
  /^id_(?:rsa|dsa|ecdsa|ed25519)$/i,
  /^(?:credentials|secrets|service-?account.*)\.json$/i,
];

const LOCKFILE = /(?:^|\/)(?:package-lock\.json|packages\.lock\.json|pnpm-lock\.yaml|yarn\.lock|Cargo\.lock)$/;
const CONFIG_FILE = /(?:^|\/)(?:\.env[^/]*|Dockerfile[^/]*|[^/]+\.(?:ya?ml|toml|ini|conf|cfg|properties|sh|ps1))$/i;

// --- Credenciales ---

const TOKENS = [
  ["clave privada", /-----BEGIN (?:[A-Z]+ )*PRIVATE KEY(?: BLOCK)?-----/],
  ["clave de AWS", /\b(?:AKIA|ASIA)[A-Z0-9]{16}\b/],
  ["token de GitHub", /\b(?:gh[pousr]_[A-Za-z0-9]{36,}|github_pat_\w{40,})/],
  ["token de GitLab", /\bglpat-[\w-]{20,}/],
  ["token de Slack", /\bxox[abeprs]-[\w-]{10,}/],
  ["webhook de Slack o Discord", /hooks\.slack\.com\/services\/\w+\/\w+\/\w+|discord(?:app)?\.com\/api\/webhooks\/\d+\/[\w-]+/],
  ["clave de Google", /\bAIza[\w-]{35}/],
  ["clave de Stripe", /\b(?:[sr]k_(?:live|test)|whsec)_[A-Za-z0-9]{16,}/],
  ["clave de Anthropic u OpenAI", /\bsk-(?:ant-|proj-|svcacct-)?[\w-]{32,}/],
  ["token de npm", /\bnpm_[A-Za-z0-9]{36}\b/],
  ["clave de SendGrid", /\bSG\.[\w-]{16,}\.[\w-]{16,}/],
  ["clave de Azure Storage", /\bAccountKey=[A-Za-z0-9+/]{40,}/i],
  ["JWT", /\beyJ[\w-]{10,}\.eyJ[\w-]{10,}\.[\w-]{10,}/],
  ["clave de LiveKit", /\bAPI[A-Za-z0-9]{8,}["']?\s*:\s*["']?[A-Za-z0-9+/=]{20,}/],
];

// Nombre que termina en una palabra sensible: dbPassword, LIVEKIT_API_SECRET...
const SECRET_NAME =
  "[\\w.-]*(?:passw(?:or)?d|passphrase|pwd|contraseña|clave|secret|token|credentials?|(?:api|access|private|secret|signing|encryption|jwt)[_-]?key)";

const ASSIGNMENTS = [
  // password = "valor", "ApiKey": "valor", const token: string = 'valor'
  new RegExp(`${SECRET_NAME}["']?\\]?\\s*(?::\\s*\\w+\\s*)?(?:=>|:=|[:=])\\s*[@$]?(["'\`])(?<value>(?:(?!\\1)\\S){8,})\\1`, "giu"),
  // Cadena de conexión: Host=db;Password=<valor>
  /;\s*(?:password|pwd)\s*=\s*(?<value>[^;"'\s]+)/gi,
  // URL con credenciales: postgres://usuario:<valor>@host
  /\b[a-z][a-z0-9+.-]*:\/\/[^\s:@/"'`]*:(?<value>[^\s@/"'`]+)@/gi,
];

// Valor sin comillas. Solo en archivos de configuración; en código sería una variable.
const CONFIG_ASSIGNMENT = new RegExp(
  `^\\s*(?:-\\s*)?(?:(?:export|ENV|ARG)\\s+)?${SECRET_NAME}\\s*[:=]\\s*(?<value>[^\\s"'#]{8,})\\s*(?:#.*)?$`,
  "giu",
);

const PLACEHOLDERS = [
  /^\$\{[^:}]+(?::?\?[^}]*)?\}$/, // ${VAR} y ${VAR:?error}, pero no ${VAR:-valor}
  /^\$\(?[A-Za-z_][\w:.]*\)?$/, // $VAR, $env:VAR
  /^\{\{.*\}\}$|^\{[\w.]+\}$|^%\w+%$|^<[^>]*>$/,
  /^(?:x+|\*+|\.+)$/i,
  /^(?:change[_-]?me|replace[_-]?me|your[_-].*|tu[_-].*|cambiar.*|placeholder|undefined|contraseña|password|string)$/i,
  // Nombres de campos, no valores: "access_token", "new-password"
  /^(?:access|refresh|id|api|csrf|xsrf|auth|new|current|reset|client)[_-](?:token|key|secret|password)$/i,
];

const isPlaceholder = (value) => PLACEHOLDERS.some((pattern) => pattern.test(value));

// --- Datos personales ---

const digitsOf = (text) => text.replace(/\D/g, "");

function isCard(text) {
  const digits = digitsOf(text);
  if (!/^(?:4\d{15}|5[1-5]\d{14}|2[2-7]\d{14}|3[47]\d{13}|6(?:011|5\d\d)\d{12})$/.test(digits)) return false;
  if (/^(?:4242){4}$|^41{15}$/.test(digits)) return false; // Tarjetas de prueba públicas.
  const sum = [...digits].reverse().reduce((total, digit, i) => {
    const n = Number(digit) * (i % 2 ? 2 : 1);
    return total + (n > 9 ? n - 9 : n);
  }, 0);
  return sum % 10 === 0;
}

function isIban(text) {
  const iban = text.replace(/\s/g, "");
  if (iban.length < 15 || iban.length > 34) return false;
  const numeric = (iban.slice(4) + iban.slice(0, 4)).replace(/[A-Z]/g, (c) => c.charCodeAt(0) - 55);
  return BigInt(numeric) % 97n === 1n;
}

function isRut(text) {
  const [body, check] = text.replace(/\./g, "").toUpperCase().split("-");
  const sum = [...body].reverse().reduce((total, digit, i) => total + Number(digit) * (2 + (i % 6)), 0);
  return check === "0K987654321"[sum % 11];
}

function isDni(text) {
  const number = text.replace(/^[XYZ]/, (c) => "XYZ".indexOf(c)).slice(0, -1);
  return "TRWAGMYFPDXBNJZSQVHLCKE"[Number(number) % 23] === text.at(-1);
}

function isRealEmail(text) {
  const [user, domain] = text.toLowerCase().split("@");
  if (/(?:^|\.)(?:example\.(?:com|org|net)|example|test|invalid|localhost|local)$/.test(domain)) return false;
  if (/\.(?:png|jpe?g|gif|svg|webp|avif|ico|css|js|ts)$/.test(domain)) return false; // icono@2x.png
  return !/^(?:git|no-?reply)$/.test(user);
}

function isPhone(text) {
  const digits = digitsOf(text);
  return digits.length >= 10 && digits.length <= 15 && !/^1\d{3}55501\d\d$/.test(digits); // 555-01xx es ficticio.
}

const PII = [
  ["correo electrónico", /[\w.%+-]+@[a-z0-9-]+(?:\.[a-z0-9-]+)*\.[a-z]{2,}\b/gi, isRealEmail],
  ["teléfono", /(?<![\w+])\+[1-9](?:[\s().-]{0,2}\d){9,14}(?!\d)/g, isPhone],
  ["tarjeta bancaria", /(?<![\w.-])\d(?:[ -]?\d){14,15}(?![\w-])/g, isCard],
  ["IBAN", /\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){2,7}(?: ?[A-Z0-9]{1,3})?\b/g, isIban],
  ["RUT", /(?<![\w.-])(?:\d{1,2}\.\d{3}\.\d{3}|\d{7,8})-[\dkK](?![\w-])/g, isRut],
  ["DNI o NIE", /\b(?:\d{8}|[XYZ]\d{7})[A-Z]\b/g, isDni],
  ["CURP", /\b[A-Z][AEIOUX][A-Z]{2}\d{6}[HMX][A-Z]{5}[A-Z0-9]\d\b/g, () => true],
  ["SSN", /(?<![\w-])(?!000|666|9)\d{3}-(?!00)\d{2}-(?!0000)\d{4}(?![\w-])/g, () => true],
];

// --- API ---

/** Indica si un archivo no debe versionarse nunca, sea cual sea su contenido. */
export function isForbiddenFile(path) {
  const name = path.split("/").at(-1);
  return FORBIDDEN_FILES.some((pattern) => pattern.test(name));
}

/** Devuelve los tipos de fuga encontrados en una línea, nunca los valores. */
export function scanLine(line, path = "") {
  if (IGNORE.test(line)) return [];

  const found = new Set();
  for (const [name, pattern] of TOKENS) if (pattern.test(line)) found.add(name);

  const isLockfile = LOCKFILE.test(path);
  if (!isLockfile) {
    const patterns = CONFIG_FILE.test(path) ? [...ASSIGNMENTS, CONFIG_ASSIGNMENT] : ASSIGNMENTS;
    for (const pattern of patterns) {
      for (const match of line.matchAll(pattern)) {
        if (!isPlaceholder(match.groups.value)) found.add("credencial escrita en el código");
      }
    }
    for (const [name, pattern, isValid] of PII) {
      for (const [text] of line.matchAll(pattern)) if (isValid(text)) found.add(name);
    }
  }
  return [...found];
}
