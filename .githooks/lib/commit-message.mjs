// Valida un mensaje según Conventional Commits 1.0.0.
export const TYPES = [
  "feat", "fix", "docs", "style", "refactor", "perf",
  "test", "build", "ci", "chore", "revert",
];

const HEADER = new RegExp(`^(?:${TYPES.join("|")})(?:\\([\\w./-]+\\))?!?: \\S.*$`);

/** Devuelve la descripción del problema, o null si el mensaje es válido. */
export function checkMessage(message, { isMerge = false } = {}) {
  const lines = message.split(/\r?\n/).filter((line) => !line.startsWith("#"));
  while (lines.length && !lines[0].trim()) lines.shift();

  const header = lines[0] ?? "";
  if (isMerge && header.startsWith("Merge ")) return null; // Mensaje generado por git merge.
  if (!HEADER.test(header)) return `título no válido: «${header}»`;
  if (lines[1]?.trim()) return "falta una línea en blanco entre el título y el cuerpo";
  return null;
}
