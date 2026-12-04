// Hook commit-msg: rechaza los mensajes que no sigan Conventional Commits.
import { execFileSync } from "node:child_process";
import { existsSync, readFileSync } from "node:fs";
import { TYPES, checkMessage } from "./lib/commit-message.mjs";

const mergeHead = execFileSync("git", ["rev-parse", "--git-path", "MERGE_HEAD"], { encoding: "utf8" }).trim();
const isMerge = existsSync(mergeHead) || /^(?:merge|pull)\b/.test(process.env.GIT_REFLOG_ACTION ?? "");

const problem = checkMessage(readFileSync(process.argv[2], "utf8"), { isMerge });
if (problem) {
  console.error(`Commit rechazado: ${problem}\n`);
  console.error("Formato:  tipo(ámbito opcional): descripción");
  console.error(`Tipos:    ${TYPES.join(", ")}`);
  console.error("Ejemplo:  feat(api): agregar endpoint de token de voz");
  console.error("Un cambio incompatible lleva «!» antes de los dos puntos: feat(api)!: ...");
  process.exitCode = 1;
}
