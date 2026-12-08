// The Welcome window's step flow and Build Workspace's progress events (M.ORCH-T3743). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { buildAnswer, buildReduce, buildStart, isRepoName, welcomeCloseLabel, welcomeNeeded, welcomeSteps, type BuildEvent, type WelcomeStatus } from "../src/renderer/dialogs/welcome.ts";

const fresh: WelcomeStatus = {
  missingTools: ["git", "Claude Code"],
  claudeMissing: true,
  gitHubSignedIn: false,
  workspaceRoot: "D:/Projects",
  workspaceEmpty: true,
  claudeSignedIn: false,
  firstRepo: null,
};
const ready: WelcomeStatus = { missingTools: [], claudeMissing: false, gitHubSignedIn: true, workspaceRoot: "D:/Projects", workspaceEmpty: false, claudeSignedIn: true, firstRepo: "D:/Projects/hello" };

void test("the steps come in WPF's order and say what's left", () => {
  const steps = welcomeSteps(fresh, false);
  assert.deepEqual(steps.map((s) => s.id), ["tools", "claude", "github", "workspace", "firstRepo"]);
  assert.ok(steps.every((s) => !s.done));
  assert.equal(steps[0]?.detail, "Missing: git, Claude Code. Installs them with winget and Claude Code's own installer.");
});

void test("sign-in waits for Claude Code, the first repo for GitHub and a workspace, and nothing runs while busy", () => {
  const byId = (status: WelcomeStatus, busy = false) => new Map(welcomeSteps(status, busy).map((s) => [s.id, s]));
  assert.equal(byId(fresh).get("claude")?.enabled, false);
  assert.equal(byId(fresh).get("firstRepo")?.enabled, false);
  assert.equal(byId({ ...fresh, gitHubSignedIn: true, workspaceEmpty: false }).get("firstRepo")?.enabled, true);
  assert.ok(welcomeSteps(ready, true).every((s) => !s.enabled));
});

void test("done, the window opens the dashboard and isn't needed again", () => {
  assert.ok(welcomeSteps(ready, false).every((s) => s.done));
  assert.equal(welcomeCloseLabel(ready), "Open the dashboard");
  assert.equal(welcomeCloseLabel(fresh), "Skip for now");
  assert.equal(welcomeNeeded(ready), false);
  assert.equal(welcomeNeeded({ ...ready, claudeSignedIn: false }), true);
});

void test("a repo name is GitHub's", () => {
  assert.ok(isRepoName("my-repo_1.0"));
  assert.equal(isRepoName("has space"), false);
  assert.equal(isRepoName(".."), false);
  assert.equal(isRepoName("x".repeat(101)), false);
});

void test("progress events build the log, ask about apps and finish", () => {
  const events: BuildEvent[] = [
    { kind: "line", text: "Cloning a" },
    { kind: "cloned", cloned: 2, alreadyThere: 1, failed: ["b: denied"], retries: ['git clone https://x/b "D:/W/b"'] },
    { kind: "askApps", apps: ["App1", "App2"] },
  ];
  const asked = events.reduce(buildReduce, buildStart);
  assert.deepEqual(asked.lines, ["Cloning a", "", "Cloned 2, 1 already there, 1 failed.", "  b: denied", "To retry one later:", '  git clone https://x/b "D:/W/b"']);
  assert.deepEqual(asked.askApps, ["App1", "App2"]);
  assert.equal(asked.working, true);
  const no = buildAnswer(asked, false);
  assert.deepEqual([no.working, no.succeeded, no.button], [false, true, "Open the dashboard"]);
  const yes = buildReduce(buildAnswer(asked, true), { kind: "appsDone", failed: [] });
  assert.equal(yes.lines.at(-1), "All apps installed.");
  assert.equal(yes.button, "Open the dashboard");
});

void test("no apps finishes at once, and a failure closes", () => {
  const cloned = buildReduce(buildStart, { kind: "cloned", cloned: 1, alreadyThere: 0, failed: [], retries: [] });
  assert.equal(buildReduce(cloned, { kind: "askApps", apps: [] }).working, false);
  const failed = buildReduce(buildStart, { kind: "error", message: "Not empty" });
  assert.deepEqual([failed.working, failed.succeeded, failed.button, failed.lines.at(-1)], [false, false, "Close", "Not empty"]);
});
