// Hook PreToolUse: impide que Claude y sus subagentes hagan commit o push.
// Salir con código 2 bloquea el comando y envía stderr a Claude.
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";

const BLOCKED = new Set([
  "commit", "push",
  // Crean commits o mueven referencias por otra vía.
  "merge", "rebase", "cherry-pick", "revert", "am", "pull",
  "commit-tree", "update-ref", "fast-import", "send-pack", "subtree",
]);

// Un valor de opción: texto sin espacios, con posibles tramos entre comillas.
const VALUE = `(?:"[^"]*"|'[^']*'|[^\\s"'])+`;
// Opciones globales entre `git` y el subcomando: -C ruta, -c clave=valor, --no-pager...
const GLOBAL_OPTION = `(?:(?:-[Cc]|--git-dir|--work-tree|--namespace|--config-env)\\s+${VALUE}|-${VALUE})`;
// Admite también git.exe, rutas completas y listas como ['git', 'commit'].
const GIT_CALL = new RegExp(
  `(?<![\\w.-])git(?:\\.exe)?["']?[\\s,]+(?:${GLOBAL_OPTION}\\s+)*["']?([a-z][\\w-]*)`,
  "gi",
);

function resolveAlias(name, cwd) {
  try {
    return execFileSync("git", ["config", "--get", `alias.${name}`], {
      cwd,
      encoding: "utf8",
      stdio: ["ignore", "pipe", "ignore"],
    }).trim();
  } catch {
    return ""; // No es un alias.
  }
}

function findBlocked(command, cwd, depth = 0) {
  const text = command.replace(/[\\`^]\r?\n/g, " "); // Une líneas continuadas.

  if (/\bgit\b[^\n]*\balias\.\w/i.test(text)) return "alias";
  if (/\bgh(?:\.exe)?\s+pr\s+(?:create|merge)\b/i.test(text)) return "gh pr";

  for (const [, name] of text.matchAll(GIT_CALL)) {
    const subcommand = name.toLowerCase();
    if (BLOCKED.has(subcommand)) return subcommand;
    if (depth >= 5) continue;

    const alias = resolveAlias(subcommand, cwd);
    if (!alias) continue;
    const expanded = alias.startsWith("!") ? alias.slice(1) : `git ${alias}`;
    const found = findBlocked(expanded, cwd, depth + 1);
    if (found) return found;
  }
  return null;
}

try {
  const input = JSON.parse(readFileSync(0, "utf8"));
  const found = findBlocked(input.tool_input?.command ?? "", input.cwd);
  if (found) {
    console.error(
      `Bloqueado (${found}): en este repositorio los agentes no pueden hacer commit ni push. ` +
        "No busques un rodeo: entrega el comando al usuario para que lo ejecute, o sugiérele /commit.",
    );
    process.exitCode = 2;
  }
} catch (error) {
  // Ante la duda, bloquear.
  console.error(`El hook de git falló y bloqueó el comando: ${error.message}`);
  process.exitCode = 2;
}
