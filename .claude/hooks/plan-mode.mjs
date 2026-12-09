// Fuerza que la planificación en modo plan la haga el agente `planificador`. Atiende tres eventos:
// - UserPromptSubmit: en modo plan, añade un aviso al contexto de Claude.
// - PreToolUse (ExitPlanMode): bloquea si no se llamó a `planificador` desde la última aprobación.
// - PostToolUse (ExitPlanMode): recuerda guardar los documentos SDD tras aprobar el plan.
import { readFileSync } from "node:fs";

const AVISO = `Modo plan: la planificación la hace obligatoriamente el agente \`planificador\` (herramienta Agent, subagent_type \`planificador\`). No planifiques tú ni uses el agente \`Plan\`.
- Pásale la petición del usuario literal.
- Presenta con ExitPlanMode un resumen que indique la carpeta \`.claude/plans/NNN-slug/\` donde se guardará el plan.
- En cuanto se apruebe, pide al \`planificador\` que guarde los cuatro archivos SDD (intent, specs, plan y tasks) antes de implementar nada.
Si eres un subagente, ignora este aviso.`;

const POST = "Plan aprobado: pide ahora a `planificador` que guarde los cuatro documentos SDD en `.claude/plans/NNN-slug/` antes de implementar.";

// Recorre el transcript (JSONL) y devuelve si hubo una llamada a `planificador`
// posterior a la última ExitPlanMode aprobada (o desde el inicio si no hubo ninguna).
function plannerCalledSinceApproval(transcript) {
  const exitIds = new Set();
  let lastPlanner = -1;
  let lastApproved = -1;
  transcript.split("\n").forEach((line, index) => {
    if (!line.trim()) return;
    let entry;
    try {
      entry = JSON.parse(line);
    } catch {
      return;
    }
    const content = entry?.message?.content;
    if (!Array.isArray(content)) return;
    for (const block of content) {
      if (block?.type === "tool_use") {
        if (block.name === "Agent" && block.input?.subagent_type === "planificador") lastPlanner = index;
        if (block.name === "ExitPlanMode") exitIds.add(block.id);
      } else if (block?.type === "tool_result" && exitIds.has(block.tool_use_id) && !block.is_error) {
        lastApproved = index;
      }
    }
  });
  return lastPlanner > lastApproved;
}

try {
  const input = JSON.parse(readFileSync(0, "utf8"));

  if (input.hook_event_name === "UserPromptSubmit") {
    if (input.permission_mode === "plan") console.log(AVISO);
  } else if (input.hook_event_name === "PostToolUse") {
    console.log(
      JSON.stringify({ hookSpecificOutput: { hookEventName: "PostToolUse", additionalContext: POST } }),
    );
  } else if (input.hook_event_name === "PreToolUse") {
    let transcript;
    try {
      transcript = readFileSync(input.transcript_path, "utf8");
    } catch (error) {
      console.error(
        `Bloqueado: no se pudo leer el transcript para comprobar que el plan lo hizo \`planificador\` (${error.message}). ` +
          "Ante la duda se bloquea. Lanza el agente `planificador` (Agent, subagent_type planificador) y reintenta.",
      );
      process.exitCode = 2;
    }
    if (transcript !== undefined && !plannerCalledSinceApproval(transcript)) {
      console.error(
        "Bloqueado: en modo plan la planificación la hace el agente `planificador`. Llámalo con la herramienta Agent " +
          "(subagent_type: planificador), pásale la petición literal y presenta su resumen con ExitPlanMode.",
      );
      process.exitCode = 2;
    }
  }
} catch (error) {
  // Ante la duda, bloquear.
  console.error(`El hook de modo plan falló y bloqueó la acción: ${error.message}`);
  process.exitCode = 2;
}
