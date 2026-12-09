// Fuerza el uso de los agentes del proyecto. Atiende dos eventos:
// - UserPromptSubmit: lo que se escribe en stdout se añade al contexto de Claude.
// - PreToolUse (Edit, Write, NotebookEdit): solo `implementador` modifica el repositorio;
//   `planificador` solo puede escribir dentro de `.claude/plans/`.
import { readFileSync } from "node:fs";
import { isAbsolute, relative, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = fileURLToPath(new URL("../../", import.meta.url));

const REMINDER = `El usuario pide expresamente que uses los agentes del proyecto mediante la herramienta Agent. No necesitas pedir permiso para lanzarlos.
- Buscar o entender código: \`explorador\`.
- Crear o modificar archivos del repositorio: \`implementador\`. La sesión principal tiene bloqueadas las ediciones.
- Planificar una tarea: \`planificador\`. Guarda los planes SDD en \`.claude/plans/NNN-slug/\`.
- Revisar cada implementación: \`supervisor\`, con la petición original y los informes de los otros agentes.
Sigue el flujo de AGENTS.md. En cambios triviales basta con \`implementador\`. Si el mensaje no requiere explorar ni modificar el repositorio, responde directamente.
Si eres un subagente, ignora este aviso.`;

function isInside(base, file, cwd) {
  const path = relative(base, resolve(cwd ?? ROOT, file));
  return path !== ".." && !path.startsWith(`..${sep}`) && !isAbsolute(path);
}

const isInsideRepo = (file, cwd) => isInside(ROOT, file, cwd);
const isInsidePlans = (file, cwd) => isInside(resolve(ROOT, ".claude", "plans"), file, cwd);

try {
  const input = JSON.parse(readFileSync(0, "utf8"));

  if (input.hook_event_name === "UserPromptSubmit") {
    console.log(REMINDER);
  } else if (input.agent_type !== "implementador") {
    const file = input.tool_input?.file_path ?? input.tool_input?.notebook_path;
    // Fuera del repositorio (memoria, temporales, planes) no se aplica la regla.
    if (input.agent_type === "planificador" && file && isInsidePlans(file, input.cwd)) {
      // Permitido: el planificador guarda sus documentos en .claude/plans/.
    } else if (input.agent_type === "planificador" && file && isInsideRepo(file, input.cwd)) {
      console.error("Bloqueado: el agente `planificador` solo puede escribir dentro de `.claude/plans/`.");
      process.exitCode = 2;
    } else if (!file || isInsideRepo(file, input.cwd)) {
      console.error(
        "Bloqueado: solo el agente `implementador` modifica archivos de este repositorio. " +
          "No busques un rodeo por la shell. Si eres la sesión principal, delega el cambio con la herramienta Agent " +
          "(subagent_type: implementador) y pide después la revisión a `supervisor`. " +
          "Si eres otro subagente, devuelve el cambio propuesto en tu informe.",
      );
      process.exitCode = 2;
    }
  }
} catch (error) {
  // Ante la duda, bloquear.
  console.error(`El hook de agentes falló y bloqueó la acción: ${error.message}`);
  process.exitCode = 2;
}
