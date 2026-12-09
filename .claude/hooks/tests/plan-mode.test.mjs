import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";

const HOOKS = fileURLToPath(new URL("../", import.meta.url));
const ROOT = fileURLToPath(new URL("../../../", import.meta.url));
const dir = mkdtempSync(join(tmpdir(), "plan-mode-"));

function run(script, input) {
  const r = spawnSync("node", [join(HOOKS, script)], { input: JSON.stringify(input), encoding: "utf8" });
  return { code: r.status, out: r.stdout, err: r.stderr };
}

const line = (role, content) => JSON.stringify({ type: role, message: { role, content } });
const use = (id, name, input = {}) => line("assistant", [{ type: "tool_use", id, name, input }]);
const result = (id, isError = false) =>
  line("user", [{ type: "tool_result", tool_use_id: id, content: "x", is_error: isError }]);
const planner = (id) => use(id, "Agent", { subagent_type: "planificador", prompt: "p" });

function transcript(name, lines) {
  const file = join(dir, name);
  writeFileSync(file, lines.join("\n") + "\n");
  return file;
}

const exitPlan = (transcript_path) => run("plan-mode.mjs", { hook_event_name: "PreToolUse", tool_name: "ExitPlanMode", transcript_path });

test("UserPromptSubmit en modo plan imprime el aviso", () => {
  const r = run("plan-mode.mjs", { hook_event_name: "UserPromptSubmit", permission_mode: "plan" });
  assert.equal(r.code, 0);
  assert.match(r.out, /planificador/);
});

test("UserPromptSubmit fuera de modo plan no imprime nada", () => {
  const r = run("plan-mode.mjs", { hook_event_name: "UserPromptSubmit", permission_mode: "default" });
  assert.equal(r.code, 0);
  assert.equal(r.out, "");
});

test("ExitPlanMode se bloquea sin planificador", () => {
  const r = exitPlan(transcript("sin.jsonl", [use("a", "Read")]));
  assert.equal(r.code, 2);
  assert.match(r.err, /planificador/);
});

test("ExitPlanMode se permite con planificador", () => {
  const r = exitPlan(transcript("con.jsonl", [planner("p1"), result("p1")]));
  assert.equal(r.code, 0);
});

test("ExitPlanMode se bloquea si el planificador fue antes de una ExitPlanMode aprobada", () => {
  const r = exitPlan(transcript("previo.jsonl", [planner("p1"), use("e1", "ExitPlanMode"), result("e1")]));
  assert.equal(r.code, 2);
});

test("ExitPlanMode rechazada no cuenta como aprobada", () => {
  const r = exitPlan(transcript("rechazo.jsonl", [planner("p1"), use("e1", "ExitPlanMode"), result("e1", true)]));
  assert.equal(r.code, 0);
});

test("ExitPlanMode se permite con un planificador nuevo tras la aprobación", () => {
  const r = exitPlan(
    transcript("nuevo.jsonl", [planner("p1"), use("e1", "ExitPlanMode"), result("e1"), planner("p2")]),
  );
  assert.equal(r.code, 0);
});

test("ExitPlanMode se bloquea si el transcript no se puede leer", () => {
  const r = exitPlan(join(dir, "no-existe.jsonl"));
  assert.equal(r.code, 2);
  assert.match(r.err, /transcript/);
});

test("PostToolUse devuelve el recordatorio como additionalContext", () => {
  const r = run("plan-mode.mjs", { hook_event_name: "PostToolUse", tool_name: "ExitPlanMode" });
  assert.equal(r.code, 0);
  assert.match(JSON.parse(r.out).hookSpecificOutput.additionalContext, /Plan aprobado/);
});

const write = (agent_type, file_path) =>
  run("require-agents.mjs", { hook_event_name: "PreToolUse", agent_type, cwd: ROOT, tool_input: { file_path } });

test("planificador puede escribir dentro de .claude/plans/", () => {
  assert.equal(write("planificador", join(ROOT, ".claude", "plans", "003-x", "intent.md")).code, 0);
});

test("planificador no puede escribir fuera de .claude/plans/", () => {
  const r = write("planificador", join(ROOT, "README.md"));
  assert.equal(r.code, 2);
  assert.match(r.err, /\.claude\/plans/);
});

test("planificador no escapa de .claude/plans/ con ..", () => {
  assert.equal(write("planificador", join(ROOT, ".claude", "plans", "..", "settings.json")).code, 2);
  assert.equal(write("planificador", ".claude/plans/../../README.md").code, 2);
});

test("otros agentes siguen bloqueados dentro del repositorio", () => {
  assert.equal(write("explorador", join(ROOT, ".claude", "plans", "003-x", "intent.md")).code, 2);
  assert.equal(write("implementador", join(ROOT, "README.md")).code, 0);
});
