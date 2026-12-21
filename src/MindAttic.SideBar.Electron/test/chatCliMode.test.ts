// The CliLite window's Claude-CLI mode (M.ORCH-T5510): which slash commands the window runs itself, the title bar's repo,
// the status line's model and mode, and the working line's clock. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { modeLabel, modelLabel, parseCliCommand, repoTitle, workingLine } from "../src/renderer/chat/cliMode.ts";

test("/model alone asks for the model; /model <id> switches", () => {
  assert.deepEqual(parseCliCommand("/model"), { kind: "model", model: null });
  assert.deepEqual(parseCliCommand("  /model claude-sonnet-5-5  "), { kind: "model", model: "claude-sonnet-5-5" });
  assert.deepEqual(parseCliCommand("/MODEL opus"), { kind: "model", model: "opus" });
});

test("/plan turns plan mode on, /plan off turns it off", () => {
  assert.deepEqual(parseCliCommand("/plan"), { kind: "plan", on: true });
  assert.deepEqual(parseCliCommand("/plan on"), { kind: "plan", on: true });
  assert.deepEqual(parseCliCommand("/plan off"), { kind: "plan", on: false });
});

test("anything else goes to Claude Code, /goal included", () => {
  assert.equal(parseCliCommand("/goal ship it"), undefined);
  assert.equal(parseCliCommand("/plan the refactor"), undefined);
  assert.equal(parseCliCommand("/model a b"), undefined);
  assert.equal(parseCliCommand("/models"), undefined);
  assert.equal(parseCliCommand("please /model"), undefined);
  assert.equal(parseCliCommand(""), undefined);
});

test("the title is the repo folder's name", () => {
  assert.equal(repoTitle("D:\\Projects\\MindAttic\\Prose"), "Prose");
  assert.equal(repoTitle("D:/Projects/MindAttic/IdiotProof/"), "IdiotProof");
  assert.equal(repoTitle(""), "CliLite");
  assert.equal(repoTitle(undefined, "Chat"), "Chat");
});

test("model ids read as Claude Code's status line shows them", () => {
  assert.equal(modelLabel("claude-opus-5-5"), "Opus 5.5");
  assert.equal(modelLabel("claude-sonnet-4-5-20250929"), "Sonnet 4.5");
  assert.equal(modelLabel("custom-model"), "custom-model");
  assert.equal(modelLabel(null), "");
});

test("modes read as Claude Code's, the default showing nothing", () => {
  assert.equal(modeLabel("plan"), "⏸ plan mode on");
  assert.equal(modeLabel("acceptEdits"), "⏵⏵ accept edits on");
  assert.equal(modeLabel("auto"), "⏵⏵ auto mode on");
  assert.equal(modeLabel("default"), "");
  assert.equal(modeLabel(null), "");
});

test("the working line counts seconds, then minutes", () => {
  assert.equal(workingLine(0), "Working… (0s · esc to interrupt)");
  assert.equal(workingLine(12_400), "Working… (12s · esc to interrupt)");
  assert.equal(workingLine(83_000), "Working… (1m 23s · esc to interrupt)");
  assert.equal(workingLine(-5), "Working… (0s · esc to interrupt)");
});
