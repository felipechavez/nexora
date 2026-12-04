// Busca credenciales y PII. Termina con código 1 si encuentra algo.
//   node .githooks/scan-leaks.mjs         líneas añadidas en el área de preparación
//   node .githooks/scan-leaks.mjs --all   todos los archivos no ignorados
import { execFileSync } from "node:child_process";
import { existsSync, readFileSync, statSync } from "node:fs";
import { join } from "node:path";
import { isForbiddenFile, scanLine } from "./lib/leak-rules.mjs";

const git = (...args) =>
  execFileSync("git", ["-c", "core.quotepath=false", ...args], { encoding: "utf8", maxBuffer: 2 ** 29 });

const findings = [];

function checkName(path) {
  if (isForbiddenFile(path)) findings.push(`${path}  archivo de credenciales`);
}

function checkLine(path, number, line) {
  for (const type of scanLine(line, path)) findings.push(`${path}:${number}  ${type}`);
}

function scanAll() {
  const root = git("rev-parse", "--show-toplevel").trim();
  const paths = git("-C", root, "ls-files", "-z", "--cached", "--others", "--exclude-standard");
  for (const path of new Set(paths.split("\0").filter(Boolean))) {
    const file = join(root, path);
    if (!existsSync(file) || !statSync(file).isFile()) continue;
    checkName(path);
    const text = readFileSync(file, "utf8");
    if (text.includes("\0")) continue; // Binario.
    text.split(/\r?\n/).forEach((line, i) => checkLine(path, i + 1, line));
  }
}

function scanStaged() {
  const options = ["--cached", "--no-renames", "--diff-filter=d"];
  git("diff", ...options, "--name-only", "-z").split("\0").filter(Boolean).forEach(checkName);

  const diff = git(
    "diff", ...options, "-U0", "--no-color", "--no-ext-diff", "--no-textconv",
    "--src-prefix=a/", "--dst-prefix=b/",
  );
  let path = "";
  let number = 0;
  let inHeader = false;
  for (const line of diff.split("\n")) {
    if (line.startsWith("diff --git ")) {
      inHeader = true;
    } else if (inHeader && line.startsWith("+++ ")) {
      path = line.slice(4).replace(/\t$/, "").replace(/^"|"$/g, "").replace(/^b\//, "");
    } else if (line.startsWith("@@ ")) {
      inHeader = false;
      number = Number(line.match(/\+(\d+)/)[1]);
    } else if (!inHeader && line.startsWith("+")) {
      checkLine(path, number++, line.slice(1).replace(/\r$/, ""));
    }
  }
}

if (process.argv.includes("--all")) scanAll();
else scanStaged();

if (findings.length) {
  console.error(`Posibles credenciales o datos personales:\n\n  ${findings.join("\n  ")}\n`);
  console.error("Usa variables de entorno para las credenciales y datos ficticios (usuario@example.com) para la PII.");
  console.error("Si una credencial real ya se publicó, revócala: borrarla del código no basta.");
  console.error("Si es un falso positivo, añade en esa línea un comentario «scan-ignore: motivo».");
  process.exitCode = 1;
}
