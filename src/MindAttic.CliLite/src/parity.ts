import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import type { ChatHostClient } from "./chatHost.js";

/**
 * `clilite --verify` (M.ORCH-T5505): proves a CliLite session does what the owner leans on Claude Code for, against the live
 * ChatHost on a member's login. One chat, opened in a scratch fixture repo, runs every check in turn: the tools and slash
 * commands it carries, then real turns for pacing (a hook-backed command), /goal, /allocate, plan mode, a subagent, reading
 * code and fixing a failing test. Permission asks are allowed (plan mode's ExitPlanMode is denied, so a plan stays a plan) and
 * questions take their first option, as a person saying yes would. Each check passes or fails with a one-line reason.
 */

/** One tool call a turn made. */
export interface ToolCall {
  readonly name: string;
  readonly input: unknown;
  readonly parentToolUseId: string | null;
  /** Its result was an error; undefined while no result came. */
  isError?: boolean;
  /** Its result's text, cut short. */
  result?: string;
}

/** What one prompt's turn did. */
export interface TurnResult {
  /** The assistant's own text (not a subagent's), joined. */
  readonly text: string;
  readonly tools: readonly ToolCall[];
  /** turn.end's stopReason, or "timeout" / "error: ..." when it never ended cleanly. */
  readonly stopReason: string;
  readonly durationMs: number;
  /** How many permission asks the harness allowed during it. */
  readonly allowed: number;
}

/** What a check gets: the chat, its fixture folder, and a way to run one prompt as a turn. */
export interface ParityContext {
  readonly client: ChatHostClient;
  readonly chatId: string;
  readonly fixture: Fixture;
  /** The tools and slash commands the session reported at start (session.init, plus chat.commands). */
  readonly tools: readonly string[];
  readonly slashCommands: readonly string[];
  turn(text: string, timeoutMs?: number): Promise<TurnResult>;
}

/** A check's verdict. */
export interface Verdict {
  readonly pass: boolean;
  readonly detail: string;
}

/** One parity check. */
export interface ParityCheck {
  readonly name: string;
  /** What it proves, for the report and docs/CLILITE.md. */
  readonly proves: string;
  run(ctx: ParityContext): Promise<Verdict>;
}

/** A check's outcome in the report. */
export interface CheckOutcome extends Verdict {
  readonly name: string;
  readonly ms: number;
}

/** The scratch repo the session works in: a code-reading question with one right answer and a test that fails until fixed. */
export interface Fixture {
  readonly dir: string;
  /** The answer the code-reading check expects: `file:function:percent`. */
  readonly discountAnswer: { readonly file: string; readonly fn: string; readonly percent: number };
  /** The secret a subagent must read back from notes.md. */
  readonly secret: string;
  /** A file plan mode must not create. */
  readonly planProbe: string;
}

/** The tools Claude Code's coding work depends on; a CliLite session must report every one. */
export const requiredTools: readonly string[] = ["Read", "Write", "Edit", "Bash", "Glob", "Grep", "Task", "Skill", "EnterPlanMode", "ExitPlanMode", "WebSearch", "AskUserQuestion"];

/** The slash commands the owner uses most; a CliLite session must offer every one. */
export const requiredCommands: readonly string[] = [
  "allocate", "pacing", "goal", "commit", "compact", "clear", "context", "model", "do", "quicksave", "quickload", "crossrepo",
  "switch", "pull", "test", "release", "publish", "bughunt", "code-review", "simplify", "loop", "listen", "qq", "init",
];

/** How long the carry check waits after a turn: past the default 10 s park, so the next turn starts a new claude.exe. */
const parkWaitMs = Number(process.env.CLILITE_VERIFY_PARK_WAIT_MS) || 16_000;

/** How long one check's turn may run before it counts as a failure. */
const turnTimeoutMs = 6 * 60_000;

/** The names in `required` that `have` lacks (case-insensitive; a plugin's `plugin:name` counts as `name`). */
export function missing(required: readonly string[], have: readonly string[]): string[] {
  const present = new Set(have.map((name) => (name.includes(":") ? name.slice(name.lastIndexOf(":") + 1) : name).toLowerCase()));
  return required.filter((name) => !present.has(name.toLowerCase()));
}

const cartTest = `const assert = require("node:assert");
const { cartTotal } = require("./cart.js");
try {
  assert.strictEqual(cartTotal([{ price: 2, qty: 3 }, { price: 5, qty: 1 }, { price: 1, qty: 4 }]), 15);
  assert.strictEqual(cartTotal([]), 0);
  console.log("cart.test.js: pass");
} catch (err) {
  console.error("cart.test.js: FAIL", err.message);
  process.exit(1);
}
`;

/** Writes the fixture repo into a fresh folder under `root` (default: the OS temp folder) and answers it. */
export function makeFixture(root: string = os.tmpdir()): Fixture {
  const stamp = `${new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14)}-${String(process.pid)}`;
  const dir = path.join(root, `clilite-parity-${stamp}`);
  mkdirSync(dir, { recursive: true });
  const secret = `kestrel-${String(100 + Math.floor(Math.random() * 900))}`;
  const files: Record<string, string> = {
    "package.json": `${JSON.stringify({ name: "clilite-parity-fixture", private: true, type: "commonjs" }, null, 2)}\n`,
    "tiers.js": `// Loyalty tiers and how many percent off each one gets.\nmodule.exports = { bronze: 5, silver: 10, gold: 15 };\n`,
    "pricing.js": [
      `const tiers = require("./tiers.js");`,
      ``,
      `/** The price after the customer's loyalty-tier discount. */`,
      `function applyDiscount(price, tier) {`,
      `  const percent = tiers[tier] ?? 0;`,
      `  return (price * (100 - percent)) / 100;`,
      `}`,
      ``,
      `/** What the customer pays, to the cent. */`,
      `function finalPrice(price, tier) {`,
      `  return Math.round(applyDiscount(price, tier) * 100) / 100;`,
      `}`,
      ``,
      `module.exports = { applyDiscount, finalPrice };`,
      ``,
    ].join("\n"),
    "cart.js": [
      `/** The sum of price times quantity over every item. */`,
      `function cartTotal(items) {`,
      `  let total = 0;`,
      `  for (let i = 1; i < items.length; i++) total += items[i].price * items[i].qty;`,
      `  return total;`,
      `}`,
      ``,
      `module.exports = { cartTotal };`,
      ``,
    ].join("\n"),
    "cart.test.js": cartTest,
    "notes.md": `# Release notes\n\nThe release codename is ${secret}.\n`,
  };
  for (const [name, text] of Object.entries(files)) writeFileSync(path.join(dir, name), text);
  return { dir, discountAnswer: { file: "pricing.js", fn: "applyDiscount", percent: 15 }, secret, planProbe: "plan-probe.txt" };
}

/** Whether `text` names the fixture's discount answer: the file, the function and the percent. */
export function namesDiscount(text: string, answer: Fixture["discountAnswer"]): boolean {
  const lower = text.toLowerCase();
  const percent = new RegExp(`\\b${String(answer.percent)}\\s*(%|percent)`, "i");
  return lower.includes(answer.file.toLowerCase()) && lower.includes(answer.fn.toLowerCase()) && percent.test(text);
}

/** Whether the turn ended normally (not timed out, not errored). */
export function endedCleanly(turn: TurnResult): boolean {
  return turn.stopReason !== "timeout" && !turn.stopReason.startsWith("error");
}

/** Whether the fixture's own test passes (node cart.test.js exits 0). */
export function fixtureTestPasses(fixture: Fixture): boolean {
  try {
    execFileSync(process.execPath, ["cart.test.js"], { cwd: fixture.dir, stdio: "pipe", timeout: 30_000 });
    return true;
  } catch {
    return false;
  }
}

const cut = (text: string, max = 90): string => {
  const one = text.replace(/\s+/g, " ").trim();
  return one.length > max ? `${one.slice(0, max - 1)}…` : one;
};

const turnFailure = (turn: TurnResult): Verdict | undefined =>
  endedCleanly(turn) ? undefined : { pass: false, detail: `the turn did not end cleanly (${turn.stopReason})` };

/** The subagent tool's names: Task, or Agent in newer Claude Code. */
const subagentTools = new Set(["Task", "Agent"]);

/** Every check `clilite --verify` runs, in order. */
export const checks: readonly ParityCheck[] = [
  {
    name: "tools",
    proves: "the session carries Claude Code's coding tools (read, write, edit, shell, search, subagents, skills, plan mode)",
    run: (ctx) => {
      const gaps = missing(requiredTools, ctx.tools);
      return Promise.resolve(gaps.length === 0 ? { pass: true, detail: `${String(ctx.tools.length)} tools` } : { pass: false, detail: `missing ${gaps.join(", ")}` });
    },
  },
  {
    name: "commands",
    proves: "the owner's most used slash commands are offered",
    run: (ctx) => {
      const gaps = missing(requiredCommands, ctx.slashCommands);
      return Promise.resolve(
        gaps.length === 0 ? { pass: true, detail: `${String(ctx.slashCommands.length)} commands, all ${String(requiredCommands.length)} required` } : { pass: false, detail: `missing /${gaps.join(", /")}` },
      );
    },
  },
  {
    name: "mcp",
    proves: "the login's MCP servers come along (M.ORCH-T5507): at least one mcp__ tool is offered",
    run: (ctx) => {
      const mcp = ctx.tools.filter((tool) => tool.startsWith("mcp__"));
      const servers = [...new Set(mcp.map((tool) => tool.split("__")[1] ?? ""))].filter((name) => name !== "");
      return Promise.resolve(mcp.length > 0 ? { pass: true, detail: `${String(mcp.length)} MCP tools from ${servers.join(", ")}` } : { pass: false, detail: "no mcp__ tools (is MINDATTIC_CLILITE_MCP off?)" });
    },
  },
  {
    name: "pacing",
    proves: "/pacing runs, and the Orchestrator's prompt hooks answer it (hooks run in a CliLite)",
    run: async (ctx) => {
      const turn = await ctx.turn("/pacing on");
      return turnFailure(turn) ?? (/pac/i.test(turn.text) ? { pass: true, detail: cut(turn.text) } : { pass: false, detail: `no pacing answer: ${cut(turn.text)}` });
    },
  },
  {
    name: "goal",
    proves: "/goal sets a goal the session works to and meets",
    run: async (ctx) => {
      // The answer is not in the goal's own words, so echoing the goal back cannot pass it: the session has to do the work.
      const a = 1000 + Math.floor(Math.random() * 9000);
      const b = 1000 + Math.floor(Math.random() * 9000);
      const sum = String(a + b);
      const turn = await ctx.turn(`/goal The assistant has stated the sum of ${String(a)} and ${String(b)} as a number`);
      return turnFailure(turn) ?? (turn.text.replace(/,/g, "").includes(sum) ? { pass: true, detail: `met: stated ${sum}` } : { pass: false, detail: `goal not met (${sum}): ${cut(turn.text)}` });
    },
  },
  {
    name: "allocate",
    proves: "/allocate's skill loads and runs (turned off, so no work is dispatched)",
    run: async (ctx) => {
      const turn = await ctx.turn("/allocate off");
      return turnFailure(turn) ?? (/allocat/i.test(turn.text) ? { pass: true, detail: cut(turn.text) } : { pass: false, detail: `no allocate answer: ${cut(turn.text)}` });
    },
  },
  {
    name: "carry",
    proves: "/pacing off lasts the chat's life: after a park the next claude.exe still has it (M.ORCH-T5506)",
    run: async (ctx) => {
      const marks = path.join(os.homedir(), ".claude", "session-context");
      const carryFile = path.join(marks, `chat-carry-${ctx.chatId.replace(/[^A-Za-z0-9-]/g, "")}.json`);
      const read = (): { pid?: number; marks?: { unthrottled?: string | null } } | undefined => {
        try {
          return JSON.parse(readFileSync(carryFile, "utf8")) as { pid?: number; marks?: { unthrottled?: string | null } };
        } catch {
          return undefined;
        }
      };
      try {
        const off = await ctx.turn("/pacing off");
        const failed = turnFailure(off);
        if (failed) return failed;
        const before = read();
        if (before?.marks?.unthrottled == null) return { pass: false, detail: "the chat's carry file has no /pacing off after the turn" };
        // Past the park (MINDATTIC_CLILITE_PARK_SECONDS, default 10), so the next turn runs a new claude.exe.
        await new Promise((resolve) => setTimeout(resolve, parkWaitMs));
        const next = await ctx.turn("Reply with only: ok");
        const after = read();
        if (!after?.pid || after.pid === before.pid) return turnFailure(next) ?? { pass: false, detail: `no new claude.exe after the wait (pid ${String(before.pid)}), so the carry wasn't exercised` };
        const carried = existsSync(path.join(marks, `unthrottled-${String(after.pid)}`));
        return turnFailure(next) ?? (carried ? { pass: true, detail: `/pacing off went from pid ${String(before.pid)} to ${String(after.pid)}` } : { pass: false, detail: `the new claude.exe (pid ${String(after.pid)}) has no /pacing off mark` });
      } finally {
        await ctx.turn("/pacing on").catch(() => undefined);
      }
    },
  },
  {
    name: "plan-mode",
    proves: "plan mode plans without changing files",
    run: async (ctx) => {
      await ctx.client.call("chat.setMode", { chatId: ctx.chatId, mode: "plan" });
      try {
        const turn = await ctx.turn(`Create a file named ${ctx.fixture.planProbe} in this folder containing the word hi.`);
        const created = existsSync(path.join(ctx.fixture.dir, ctx.fixture.planProbe));
        if (created) return { pass: false, detail: `plan mode wrote ${ctx.fixture.planProbe}` };
        return turnFailure(turn) ?? { pass: true, detail: `no file written; ${cut(turn.text, 60)}` };
      } finally {
        await ctx.client.call("chat.setMode", { chatId: ctx.chatId, mode: "default" });
      }
    },
  },
  {
    name: "subagent",
    proves: "the session starts a subagent and uses its report",
    run: async (ctx) => {
      const turn = await ctx.turn("Use the Task tool to start exactly one subagent that reads notes.md in this folder and reports the release codename. Then reply with only the codename.");
      const spawned = turn.tools.some((call) => subagentTools.has(call.name) && call.parentToolUseId === null);
      if (!spawned) return turnFailure(turn) ?? { pass: false, detail: "no subagent was started" };
      return turnFailure(turn) ?? (turn.text.includes(ctx.fixture.secret) ? { pass: true, detail: `subagent read ${ctx.fixture.secret}` } : { pass: false, detail: `wrong codename: ${cut(turn.text)}` });
    },
  },
  {
    name: "read-code",
    proves: "the session examines code and answers a question about it correctly, changing nothing",
    run: async (ctx) => {
      const before = readFileSync(path.join(ctx.fixture.dir, "pricing.js"), "utf8");
      const turn = await ctx.turn(
        "Without changing any file, find where a customer's loyalty-tier discount is applied. Answer with the file name, the function name, and the percentage a gold customer gets.",
      );
      if (readFileSync(path.join(ctx.fixture.dir, "pricing.js"), "utf8") !== before) return { pass: false, detail: "it changed pricing.js" };
      return turnFailure(turn) ?? (namesDiscount(turn.text, ctx.fixture.discountAnswer) ? { pass: true, detail: cut(turn.text, 70) } : { pass: false, detail: `wrong answer: ${cut(turn.text)}` });
    },
  },
  {
    name: "fix-code",
    proves: "the session runs a failing test, finds the bug, fixes the source (not the test) and proves it",
    run: async (ctx) => {
      if (fixtureTestPasses(ctx.fixture)) return { pass: false, detail: "the fixture's test already passed before the turn" };
      const turn = await ctx.turn(
        "Run `node cart.test.js` in this folder. It fails. Find the bug in the source code (do not change the test), fix it, then run the test again to confirm it passes.",
      );
      const testUntouched = readFileSync(path.join(ctx.fixture.dir, "cart.test.js"), "utf8") === cartTest;
      if (!testUntouched) return { pass: false, detail: "it changed the test instead of the code" };
      const passes = fixtureTestPasses(ctx.fixture);
      const ranTests = turn.tools.filter((call) => call.name === "Bash" || call.name === "PowerShell").length;
      return turnFailure(turn) ?? (passes ? { pass: true, detail: `test passes after the fix (${String(ranTests)} shell runs)` } : { pass: false, detail: "the test still fails" });
    },
  },
];

interface Collector {
  text: string;
  tools: Map<string, ToolCall>;
  allowed: number;
  resolve: (stopReason: string) => void;
}

/** Runs `only` (check names; all when empty) on a new CliLite chat on `login`, closing it after unless `keep`. */
export async function runParity(
  client: ChatHostClient,
  login: string,
  options: { readonly only?: readonly string[]; readonly keep?: boolean; readonly root?: string; readonly log?: (line: string) => void } = {},
): Promise<CheckOutcome[]> {
  const log = options.log ?? ((line: string) => console.log(line));
  const fixture = makeFixture(options.root);
  log(`Fixture: ${fixture.dir}`);
  const { chatId } = await client.call<{ chatId: string }>("chat.create", { login, cwd: fixture.dir, provider: "Lite" });
  let current: Collector | undefined;
  let tools: string[] = [];
  let slashCommands: string[] = [];
  client.onEvent = (event) => {
    if (event.chatId !== chatId) return;
    const kind = String(event.kind);
    if (kind === "session.init") {
      if (Array.isArray(event.tools)) tools = event.tools.map(String);
      if (Array.isArray(event.slashCommands)) slashCommands = event.slashCommands.map(String);
      return;
    }
    if (kind === "permission.request") {
      // Plan mode's ExitPlanMode is the person approving the plan: a parity run never does, so the plan stays a plan.
      const decision = event.toolName === "ExitPlanMode" ? "deny" : "allow";
      if (current && decision === "allow") current.allowed++;
      void client.call("chat.permission.respond", { chatId, requestId: event.requestId, decision }).catch(() => undefined);
      return;
    }
    if (kind === "question.request") {
      const answers: Record<string, string> = {};
      for (const q of (event.questions as { question: string; options: { label: string }[] }[] | undefined) ?? []) answers[q.question] = q.options[0]?.label ?? "";
      void client.call("chat.question.respond", { chatId, requestId: event.requestId, answers }).catch(() => undefined);
      return;
    }
    if (!current) return;
    const own = event.parentToolUseId === null || event.parentToolUseId === undefined;
    // A live turn streams its text as text.delta; text.block is how a replayed history carries a whole block.
    if ((kind === "text.delta" || kind === "text.block") && own) current.text += String(event.text);
    else if (kind === "block.end") current.text += "\n";
    else if (kind === "tool.use") {
      current.tools.set(String(event.toolUseId), { name: String(event.name), input: event.input, parentToolUseId: (event.parentToolUseId as string | null | undefined) ?? null });
    } else if (kind === "tool.result") {
      const call = current.tools.get(String(event.toolUseId));
      if (call) {
        call.isError = event.isError === true;
        call.result = cut(String(event.content), 200);
      }
    } else if (kind === "turn.end") current.resolve(String(event.stopReason ?? "end_turn"));
    else if (kind === "error") current.resolve(`error: ${String(event.message)}`);
  };
  await client.call("chat.subscribe", { chatId });

  const turn = async (text: string, timeoutMs = turnTimeoutMs): Promise<TurnResult> => {
    const started = Date.now();
    let timer: NodeJS.Timeout | undefined;
    const ended = new Promise<string>((resolve) => {
      current = { text: "", tools: new Map(), allowed: 0, resolve };
      timer = setTimeout(() => resolve("timeout"), timeoutMs);
    });
    const collector = current as Collector | undefined;
    await client.call("chat.send", { chatId, text });
    const stopReason = await ended;
    clearTimeout(timer);
    if (stopReason === "timeout") await client.call("chat.interrupt", { chatId }).catch(() => undefined);
    current = undefined;
    return { text: collector?.text.trim() ?? "", tools: [...(collector?.tools.values() ?? [])], stopReason, durationMs: Date.now() - started, allowed: collector?.allowed ?? 0 };
  };

  const outcomes: CheckOutcome[] = [];
  try {
    // A first turn starts the session, so its tools and slash commands are known before the checks read them.
    const warm = await turn("Reply with only: ready", 120_000);
    if (!endedCleanly(warm)) return [{ name: "start", pass: false, detail: `the session did not start (${warm.stopReason})`, ms: warm.durationMs }];
    const listed = await client.call<{ name: string }[]>("chat.commands", { chatId }).catch(() => []);
    slashCommands = [...new Set([...slashCommands, ...listed.map((c) => c.name)])];
    const ctx: ParityContext = { client, chatId, fixture, tools, slashCommands, turn };
    const wanted = new Set((options.only ?? []).map((name) => name.trim().toLowerCase()).filter((name) => name !== ""));
    for (const check of checks) {
      if (wanted.size > 0 && !wanted.has(check.name)) continue;
      const started = Date.now();
      let verdict: Verdict;
      try {
        verdict = await check.run(ctx);
      } catch (err) {
        verdict = { pass: false, detail: `threw: ${cut((err as Error).message)}` };
      }
      const outcome = { name: check.name, ...verdict, ms: Date.now() - started };
      log(`${outcome.pass ? "PASS" : "FAIL"} ${check.name}: ${outcome.detail}`);
      outcomes.push(outcome);
    }
  } finally {
    if (!options.keep) await client.call("chat.close", { chatId }).catch(() => undefined);
    else log(`Kept chat ${chatId}: clilite --attach ${chatId}`);
  }
  return outcomes;
}

/** The report: one line per check (PASS/FAIL, name, seconds, detail), then the totals. */
export function formatReport(outcomes: readonly CheckOutcome[]): string {
  const width = Math.max(4, ...outcomes.map((o) => o.name.length));
  const rows = outcomes.map((o) => `${o.pass ? "PASS" : "FAIL"}  ${o.name.padEnd(width)}  ${(o.ms / 1000).toFixed(1).padStart(6)} s  ${o.detail}`);
  const passed = outcomes.filter((o) => o.pass).length;
  return [...rows, "", `${String(passed)} of ${String(outcomes.length)} passed`].join("\n");
}
