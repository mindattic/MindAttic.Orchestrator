// A chat's status line (M.ORCH-T5514): which statusLine setting is in force, the status JSON Claude Code gives the command,
// and running it. Run only when the owner asks: npm test.
import path from "node:path";
import { describe, expect, it } from "vitest";
import { contextTokensOf, contextWindowOf, modelDisplayName, runStatusLine, statusInput, statusLineSettingFor } from "../src/sessions/StatusLine.js";

const line = (command: string, extra: Record<string, unknown> = {}) => JSON.stringify({ statusLine: { type: "command", command, ...extra } });

describe("statusLineSettingFor", () => {
  const user = path.join("C:/cfg", "settings.json");
  const project = path.join("D:/repo", ".claude", "settings.json");
  const local = path.join("D:/repo", ".claude", "settings.local.json");

  it("takes the login's setting when the project has none", () => {
    const files: Record<string, string> = { [user]: line("user.ps1", { refreshInterval: 60 }) };
    expect(statusLineSettingFor("C:/cfg", "D:/repo", (f) => files[f])).toEqual({ command: "user.ps1", refreshInterval: 60 });
  });

  it("prefers the project's local settings, then the project's, then the login's", () => {
    const all: Record<string, string> = { [user]: line("user"), [project]: line("project"), [local]: line("local") };
    expect(statusLineSettingFor("C:/cfg", "D:/repo", (f) => all[f])?.command).toBe("local");
    const noLocal: Record<string, string> = { [user]: line("user"), [project]: line("project") };
    expect(statusLineSettingFor("C:/cfg", "D:/repo", (f) => noLocal[f])?.command).toBe("project");
  });

  it("skips broken files, other types and empty commands", () => {
    const files: Record<string, string> = {
      [local]: "{ nope",
      [project]: JSON.stringify({ statusLine: { type: "static", command: "x" } }),
      [user]: line("  "),
    };
    expect(statusLineSettingFor("C:/cfg", "D:/repo", (f) => files[f])).toBeUndefined();
  });
});

describe("statusInput", () => {
  it("carries what Claude Code's status JSON carries", () => {
    const input = statusInput({
      sessionId: "s1",
      transcriptPath: "C:/t.jsonl",
      cwd: "D:/repo",
      model: "claude-opus-5-5",
      permissionMode: "plan",
      costUsd: 0.5,
      durationMs: 1200,
    });
    expect(input).toMatchObject({
      hook_event_name: "Status",
      session_id: "s1",
      transcript_path: "C:/t.jsonl",
      cwd: "D:/repo",
      permission_mode: "plan",
      model: { id: "claude-opus-5-5", display_name: "Opus 5.5" },
      workspace: { current_dir: "D:/repo", project_dir: "D:/repo" },
      cost: { total_cost_usd: 0.5, total_duration_ms: 1200 },
    });
  });

  it("names a model as Claude Code does", () => {
    expect(modelDisplayName("claude-sonnet-4-5-20250929")).toBe("Sonnet 4.5");
    expect(modelDisplayName(null)).toBe("Claude");
    expect(modelDisplayName("other")).toBe("other");
  });
});

describe("runStatusLine", () => {
  const node = JSON.stringify(process.execPath);

  it("answers the command's output, made from the JSON on its stdin", async () => {
    const command = `${node} -e "let s='';process.stdin.on('data',d=>s+=d).on('end',()=>console.log(JSON.parse(s).model.display_name+' | repo\\n'))"`;
    const text = await runStatusLine(command, { model: { display_name: "Opus 5.5" } }, process.cwd(), process.env);
    expect(text).toBe("Opus 5.5 | repo");
  });

  it("answers null when the command fails, prints nothing or runs too long", async () => {
    expect(await runStatusLine(`${node} -e "process.exit(2)"`, {}, process.cwd(), process.env)).toBeNull();
    expect(await runStatusLine(`${node} -e ""`, {}, process.cwd(), process.env)).toBeNull();
    expect(await runStatusLine(`${node} -e "setTimeout(()=>{},5000)"`, {}, process.cwd(), process.env, 200)).toBeNull();
  });
});

// M.ORCH-T5517: the context gauge, as Claude Code fills context_window in its status JSON.
describe("context window", () => {
  const entry = (o: unknown) => JSON.stringify(o);
  const transcript = [
    entry({ type: "user", message: { content: "hi" } }),
    entry({ type: "assistant", message: { usage: { input_tokens: 10, cache_read_input_tokens: 1000, cache_creation_input_tokens: 90 } } }),
    entry({ type: "assistant", isSidechain: true, message: { usage: { input_tokens: 999999 } } }),
    "{ broken",
    "",
  ].join("\n");

  it("counts the last main-thread reply's input, cache read and cache creation", () => {
    expect(contextTokensOf("t.jsonl", () => transcript)).toBe(1100);
  });

  it("is null without a transcript or a reply", () => {
    expect(contextTokensOf(null)).toBeNull();
    expect(contextTokensOf("t.jsonl", () => undefined)).toBeNull();
    expect(contextTokensOf("t.jsonl", () => entry({ type: "user" }))).toBeNull();
  });

  it("gives Claude Code's context_window when both numbers are known", () => {
    expect(contextWindowOf(100_000, 400_000)).toEqual({ context_window_size: 400_000, total_input_tokens: 100_000, used_percentage: 25 });
    expect(contextWindowOf(900, 0)).toBeNull();
    expect(contextWindowOf(null, 400_000)).toBeNull();
    expect(contextWindowOf(500_000, 400_000)?.used_percentage).toBe(100);
  });

  it("puts it in the status JSON", () => {
    const input = statusInput({ sessionId: "s", transcriptPath: null, cwd: "D:/r", model: null, permissionMode: null, costUsd: 0, durationMs: 0, contextTokens: 36_000, contextWindow: 400_000 });
    expect(input.context_window).toEqual({ context_window_size: 400_000, total_input_tokens: 36_000, used_percentage: 9 });
  });
});
