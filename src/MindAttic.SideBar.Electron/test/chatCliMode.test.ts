// The CliLite window's Claude-CLI mode (M.ORCH-T5510): which slash commands the window runs itself, the title bar's repo,
// the status line's model and mode, and the working line's clock. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { bashContext, cliBashLines, historyMatch, modeWord, transcriptStatus, withModeSegment, titleGlyph, windowTitle, cliResultLines, cliToolLine, cliToolName, modeLabel, modelLabel, parseCliCommand, repoTitle, withBashContext, workingLine } from "../src/renderer/chat/cliMode.ts";

void test("/model alone asks for the model; /model <id> switches", () => {
  assert.deepEqual(parseCliCommand("/model"), { kind: "model", model: null });
  assert.deepEqual(parseCliCommand("  /model claude-sonnet-5-5  "), { kind: "model", model: "claude-sonnet-5-5" });
  assert.deepEqual(parseCliCommand("/MODEL opus"), { kind: "model", model: "opus" });
});

void test("/plan turns plan mode on, /plan off turns it off", () => {
  assert.deepEqual(parseCliCommand("/plan"), { kind: "plan", on: true });
  assert.deepEqual(parseCliCommand("/plan on"), { kind: "plan", on: true });
  assert.deepEqual(parseCliCommand("/plan off"), { kind: "plan", on: false });
});

void test("anything else goes to Claude Code, /goal included", () => {
  assert.equal(parseCliCommand("/goal ship it"), undefined);
  assert.equal(parseCliCommand("/plan the refactor"), undefined);
  assert.equal(parseCliCommand("/model a b"), undefined);
  assert.equal(parseCliCommand("/models"), undefined);
  assert.equal(parseCliCommand("please /model"), undefined);
  assert.equal(parseCliCommand(""), undefined);
});

void test("the title is the repo folder's name", () => {
  assert.equal(repoTitle("D:\\Projects\\MindAttic\\Prose"), "Prose");
  assert.equal(repoTitle("D:/Projects/MindAttic/IdiotProof/"), "IdiotProof");
  assert.equal(repoTitle(""), "CliLite");
  assert.equal(repoTitle(undefined, "Chat"), "Chat");
});

void test("model ids read as Claude Code's status line shows them", () => {
  assert.equal(modelLabel("claude-opus-5-5"), "Opus 5.5");
  assert.equal(modelLabel("claude-sonnet-4-5-20250929"), "Sonnet 4.5");
  assert.equal(modelLabel("custom-model"), "custom-model");
  assert.equal(modelLabel(null), "");
});

void test("modes read as Claude Code's, the default showing nothing", () => {
  assert.equal(modeLabel("plan"), "⏸ plan mode on (shift+tab to cycle)");
  assert.equal(modeLabel("acceptEdits"), "⏵⏵ accept edits on (shift+tab to cycle)");
  assert.equal(modeLabel("auto"), "⏵⏵ auto mode on (shift+tab to cycle)");
  assert.equal(modeLabel("default"), "");
  assert.equal(modeLabel(null), "");
});

void test("the working line counts seconds, then minutes", () => {
  assert.equal(workingLine(0), "Working… (0s · esc to interrupt)");
  assert.equal(workingLine(12_400), "Working… (12s · esc to interrupt)");
  assert.equal(workingLine(83_000), "Working… (1m 23s · esc to interrupt)");
  assert.equal(workingLine(-5), "Working… (0s · esc to interrupt)");
});

void test("a tool's line is Claude Code's Name(argument)", () => {
  assert.equal(cliToolLine("Bash", { command: "git status\ngit log" }), "Bash(git status)");
  assert.equal(cliToolLine("Read", { file_path: "src/app.ts" }), "Read(src/app.ts)");
  assert.equal(cliToolLine("Edit", { file_path: "src/app.ts" }), "Update(src/app.ts)");
  assert.equal(cliToolLine("Grep", { pattern: "TODO" }), "Search(TODO)");
  assert.equal(cliToolLine("Task", { description: "Find the bug", prompt: "long" }), "Task(Find the bug)");
  assert.equal(cliToolLine("TodoWrite", {}), "TodoWrite()");
  assert.equal(cliToolLine("Bash", { command: "x".repeat(200) }).length, "Bash()".length + 120);
});

void test("a result folds to its first lines and counts the rest", () => {
  assert.deepEqual(cliResultLines("a\nb\nc\nd\ne\n\n"), { lines: ["a", "b", "c"], hidden: 2 });
  assert.deepEqual(cliResultLines("only"), { lines: ["only"], hidden: 0 });
  assert.deepEqual(cliResultLines("\n\n"), { lines: ["(No content)"], hidden: 0 });
});

void test("tool names read as Claude Code's", () => {
  assert.equal(cliToolName("MultiEdit"), "Update");
  assert.equal(cliToolName("Glob"), "Search");
  assert.equal(cliToolName("WebSearch"), "Web Search");
  assert.equal(cliToolName("Bash"), "Bash");
});

void test("/exit and /quit end the chat", () => {
  assert.deepEqual(parseCliCommand("/exit"), { kind: "exit" });
  assert.deepEqual(parseCliCommand(" /QUIT "), { kind: "exit" });
  assert.equal(parseCliCommand("/exit now"), undefined);
});

// M.ORCH-T5515: bash mode.
void test("a line starting with ! is a shell command", () => {
  assert.deepEqual(parseCliCommand("!git status"), { kind: "shell", command: "git status" });
  assert.deepEqual(parseCliCommand("  ! ls -la  "), { kind: "shell", command: "ls -la" });
  assert.equal(parseCliCommand("!"), undefined);
  assert.equal(parseCliCommand("not !this"), undefined);
});

void test("bash-mode runs reach Claude in Claude Code's tags, before the message", () => {
  const runs = [{ command: "ls", stdout: "a.txt\nb.txt\n", stderr: "" }];
  assert.equal(bashContext(runs), "<bash-input>ls</bash-input>\n<bash-stdout>a.txt\nb.txt</bash-stdout><bash-stderr></bash-stderr>");
  assert.equal(withBashContext(runs, "what changed?"), `${bashContext(runs)}\n\nwhat changed?`);
  assert.equal(withBashContext([], "hi"), "hi");
});

// M.ORCH-T5516: the window's title carries the chat's state, as a Claude CLI's terminal title does.
void test("the title's glyph follows the chat's state", () => {
  assert.equal(titleGlyph("busy"), "◑");
  assert.equal(titleGlyph("asking"), "?");
  assert.equal(titleGlyph("idle"), "○");
  assert.equal(titleGlyph(undefined), "");
  assert.equal(windowTitle("busy", "D:/Projects/MindAttic/Prose"), "◑ Prose");
  assert.equal(windowTitle(null, "D:/Projects/MindAttic/Prose"), "Prose");
});

// M.ORCH-T5518: Ctrl+R searches earlier prompts, newest first, each prompt once.
void test("historyMatch finds the newest earlier prompt containing the text, then older ones", () => {
  const history = ["fix the build", "run git status", "Fix the BUILD", "fix the build", "hello"];
  assert.equal(historyMatch(history, "build"), "fix the build");
  assert.equal(historyMatch(history, "build", 1), "Fix the BUILD");
  assert.equal(historyMatch(history, "build", 2), undefined);
  assert.equal(historyMatch(history, ""), "hello");
  assert.equal(historyMatch([], "x"), undefined);
});

// M.ORCH-T5523: one status line, MODEL | MODE | REPO | CONTEXT [User].
void test("the mode goes in after the model, with the line's own separator", () => {
  const esc = String.fromCharCode(27);
  const sep = `  ${esc}[2m|${esc}[0m  `;
  const line = `${esc}[36mOpus 5.5${esc}[0m${sep}CliTest${sep}ctx 4%`;
  assert.equal(withModeSegment(line, "plan"), `${esc}[36mOpus 5.5${esc}[0m${sep}${esc}[34mplan${esc}[0m${sep}CliTest${sep}ctx 4%`);
  assert.equal(withModeSegment("Opus | repo", null), `Opus | ${esc}[2mdefault${esc}[0m | repo`);
  assert.equal(withModeSegment("Opus", "auto"), `Opus | ${esc}[33mauto${esc}[0m`);
  assert.equal(withModeSegment("a | b\nsecond line", null).includes("second"), false);
  assert.equal(modeWord("acceptEdits"), "accept edits");
});

// M.ORCH-T5526: the window's state comes from its own transcript.
void test("transcriptStatus is asking while an ask waits, busy while a turn runs, else idle", () => {
  const ask = { kind: "assistant", key: "t", turnId: "t", blocks: [{ type: "permission", id: "p", decision: null }] } as never;
  const answered = { kind: "assistant", key: "t", turnId: "t", blocks: [{ type: "permission", id: "p", decision: "allow" }] } as never;
  assert.equal(transcriptStatus({ items: [ask], streaming: true }), "asking");
  assert.equal(transcriptStatus({ items: [answered], streaming: true }), "busy");
  assert.equal(transcriptStatus({ items: [answered], streaming: false }), "idle");
  assert.equal(transcriptStatus({ items: [], streaming: false }), "idle");
});

// M.ORCH-T5527: a described Bash call is drawn by its description, with "$ command" under it.
void test("cliBashLines uses the description as the line and the command under it", () => {
  assert.deepEqual(cliBashLines("Bash", { command: "git status\nmore", description: "Show status" }), { head: "Show status", command: "$ git status" });
  assert.equal(cliBashLines("Bash", { command: "ls" }), undefined);
  assert.equal(cliBashLines("Read", { file_path: "x", description: "d" }), undefined);
});
