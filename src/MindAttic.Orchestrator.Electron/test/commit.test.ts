// The commit dialogs' selection, message and progress events (M.ORCH-T4104, M.ORCH-T4107). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { TreeNode } from "@mindattic/electron-react";
import {
  canCommit,
  canCommitAll,
  canPickChanged,
  canSave,
  changedCounts,
  changedStatus,
  checkState,
  clearPicks,
  commitAllLabel,
  commitAllMessage,
  commitAllReduce,
  commitAllStart,
  commitLabel,
  FAILED,
  NOTHING_TO_DO,
  PUSHED,
  commitProjectReduce,
  commitProjectStart,
  commitRunReduce,
  commitRunStart,
  createdTickets,
  detailWithTicket,
  leafLabel,
  leavesUnder,
  messageLocked,
  onThisMachine,
  pickChanged,
  saveLabel,
  ticketNote,
  toggleNode,
  type CommitAllEvent,
  type CommitProjectEvent,
  type CommitResult,
  type CommitRunEvent,
} from "../src/renderer/dialogs/commit.ts";

const leaf = (key: string): TreeNode => ({ key, label: key.split(".").at(-1) ?? key });
const ez = leaf("Mods.GTFO.EZ");
const hud = leaf("Mods.GTFO.HUD");
const gtfo: TreeNode = { key: "Mods.GTFO", label: "GTFO", children: [ez, hud] };
const valheim = leaf("Mods.Valheim");
const mods: TreeNode = { key: "Mods", label: "Mods", children: [gtfo, valheim] };
const solo = leaf("Solo");

const result = (project: string, outcome: CommitResult["outcome"], detail: string, ticketId?: string, ticketCreated = false): CommitResult => ({
  project,
  outcome,
  detail,
  ticketId,
  ticketCreated,
});

void test("only the projects with a folder here are listed", () => {
  const projects = [
    { name: "A", notCloned: false },
    { name: "B", notCloned: true },
  ];
  assert.deepEqual(onThisMachine(projects).map((p) => p.name), ["A"]);
});

void test("a branch's leaves are every leaf under it, a leaf's its own key", () => {
  assert.deepEqual(leavesUnder(mods), ["Mods.GTFO.EZ", "Mods.GTFO.HUD", "Mods.Valheim"]);
  assert.deepEqual(leavesUnder(solo), ["Solo"]);
  assert.deepEqual(leavesUnder({ key: "rule", label: "", divider: true }), []);
});

void test("a branch shows all, none or some from its leaves, and so on up", () => {
  assert.equal(checkState(mods, new Set()), false);
  const one = new Set(["Mods.GTFO.EZ"]);
  assert.equal(checkState(gtfo, one), "mixed");
  assert.equal(checkState(mods, one), "mixed");
  const both = new Set(["Mods.GTFO.EZ", "Mods.GTFO.HUD"]);
  assert.equal(checkState(gtfo, both), true);
  assert.equal(checkState(mods, both), "mixed");
  assert.equal(checkState(mods, new Set([...both, "Mods.Valheim"])), true);
  assert.equal(checkState(ez, both), true);
  assert.equal(checkState(valheim, both), false);
});

void test("a branch click picks or clears everything under it and never lands on indeterminate", () => {
  const all = toggleNode(mods, new Set(["Solo"]));
  assert.deepEqual([...all].sort(), ["Mods.GTFO.EZ", "Mods.GTFO.HUD", "Mods.Valheim", "Solo"]);
  assert.equal(checkState(mods, all), true);

  const cleared = toggleNode(mods, all);
  assert.deepEqual([...cleared], ["Solo"]);
  assert.equal(checkState(mods, cleared), false);

  const fromSome = toggleNode(gtfo, new Set(["Mods.GTFO.EZ"]));
  assert.equal(checkState(gtfo, fromSome), true);
  assert.equal(checkState(mods, fromSome), "mixed");
});

void test("a leaf click flips only that leaf", () => {
  const on = toggleNode(ez, new Set(["Solo"]));
  assert.deepEqual([...on].sort(), ["Mods.GTFO.EZ", "Solo"]);
  assert.deepEqual([...toggleNode(ez, on)], ["Solo"]);
});

void test("Pick changed picks every project with changes, and Clear none", () => {
  const projects = [{ name: "A" }, { name: "B" }, { name: "C" }, { name: "D" }];
  const counts = { A: 3, B: 0, C: null };
  assert.deepEqual([...pickChanged(projects, counts)], ["A"]);
  assert.equal(canPickChanged(counts), true);
  assert.equal(canPickChanged({ B: 0, C: null }), false);
  assert.equal(canPickChanged({}), false);
  assert.equal(clearPicks().size, 0);
});

void test("the counts cmd.commit.changes read are kept by name, a folder git can't read as null", () => {
  assert.deepEqual(changedCounts([{ name: "A", path: "D:/A", changed: 3 }, { name: "B", path: "D:/B" }]), { A: 3, B: null });
});

void test("the totals cmd.commit.run answers end the run, its own failure named first", () => {
  const running = commitRunReduce(commitRunStart(), { kind: "started", count: 2 });
  const done = commitRunReduce(running, { kind: "done", totals: { pushed: 1, nothingToDo: 0, failed: 1, error: "git broke" } });
  assert.deepEqual(done.lines.slice(1), ["  git broke", "Done: 1 pushed, 0 with nothing to do, 1 failed."]);
  assert.equal(done.failed, 1);
});

void test("a leaf's label carries its changed count once read", () => {
  assert.equal(leafLabel("EZ", undefined), "EZ");
  assert.equal(leafLabel("EZ", 0), "EZ");
  assert.equal(leafLabel("EZ", 4), "EZ  (4 changed)");
  assert.equal(leafLabel("EZ", null), "EZ  (not a git checkout)");
});

void test("the commit button counts the picks and needs a message", () => {
  assert.equal(commitLabel(0), "Commit and push");
  assert.equal(commitLabel(1), "Commit and push 1 project");
  assert.equal(commitLabel(3), "Commit and push 3 projects");
  assert.equal(canCommit(false, 1, "Fix it"), true);
  assert.equal(canCommit(true, 1, "Fix it"), false);
  assert.equal(canCommit(false, 0, "Fix it"), false);
  assert.equal(canCommit(false, 1, "  \n "), false);
});

void test("a result names its ticket when its detail doesn't", () => {
  const created = result("A", FAILED, "The push failed: rejected", "M.ORCH-T9", true);
  assert.equal(ticketNote(created), "new ticket M.ORCH-T9");
  assert.equal(detailWithTicket(created), "The push failed: rejected (new ticket M.ORCH-T9)");
  const named = result("A", FAILED, "The push failed: rejected", "M.ORCH-T9");
  assert.equal(detailWithTicket(named), "The push failed: rejected (ticket M.ORCH-T9)");
  const cited = result("A", PUSHED, "Committed and pushed abc1234 to main (M.ORCH-T9).", "M.ORCH-T9");
  assert.equal(detailWithTicket(cited), cited.detail);
  assert.equal(ticketNote(result("A", NOTHING_TO_DO, "Nothing to commit or push.")), "");
});

void test("a projects run logs each result, then the totals and its tickets", () => {
  const events: CommitRunEvent[] = [
    { kind: "started", count: 3 },
    { kind: "result", result: result("A", PUSHED, "Committed and pushed abc1234 to main (new ticket M.A-T1).", "M.A-T1", true) },
    { kind: "result", result: result("B", NOTHING_TO_DO, "Nothing to commit or push.") },
    { kind: "result", result: result("C", FAILED, "The push failed: rejected", "M.C-T7") },
    { kind: "result", result: result("MindAttic.Tickets", PUSHED, "Synced the ticket database (M.A-T1).", "M.A-T1") },
  ];
  const running = events.reduce(commitRunReduce, commitRunStart());
  assert.equal(running.busy, true);
  const done = commitRunReduce(running, { kind: "done" });
  assert.equal(done.busy, false);
  assert.deepEqual(done.lines, [
    "Committing and pushing 3 project(s)…",
    "  A: Committed and pushed abc1234 to main (new ticket M.A-T1).",
    "  B: Nothing to commit or push.",
    "  C: The push failed: rejected (ticket M.C-T7)",
    "  MindAttic.Tickets: Synced the ticket database (M.A-T1).",
    "Done: 2 pushed, 1 with nothing to do, 1 failed.",
    "New tickets: M.A-T1",
    "Tickets named: M.C-T7",
  ]);
});

void test("a projects run that throws counts a failure, and a second run keeps the earlier output", () => {
  const first = [{ kind: "started", count: 1 }, { kind: "error", message: "git broke" }, { kind: "done" }] as const;
  const once = first.reduce<ReturnType<typeof commitRunStart>>(commitRunReduce, commitRunStart());
  assert.deepEqual(once.lines, ["Committing and pushing 1 project(s)…", "  git broke", "Done: 0 pushed, 0 with nothing to do, 1 failed."]);

  const again = commitRunReduce(once, { kind: "started", count: 2 });
  assert.equal(again.failed, 0);
  assert.equal(again.busy, true);
  assert.deepEqual(again.lines.slice(-2), ["Done: 0 pushed, 0 with nothing to do, 1 failed.", "Committing and pushing 2 project(s)…"]);
});

void test("Commit project's status reads the changed count", () => {
  assert.equal(commitProjectStart().status, "Reading its git status…");
  assert.equal(changedStatus(null), "Not a git checkout git can read.");
  assert.equal(changedStatus(0), "No changed files (unpushed commits, if any, are still pushed).");
  assert.equal(changedStatus(1), "1 changed file.");
  assert.equal(changedStatus(12), "12 changed files.");
});

void test("Save turns into Close once the commit lands", () => {
  const start = commitProjectStart();
  assert.equal(saveLabel(start), "Save");
  assert.equal(canSave(start, ""), false);
  assert.equal(canSave(start, "Fix it"), true);

  const running = commitProjectReduce(start, { kind: "started" });
  assert.equal(running.status, "Committing and pushing…");
  assert.equal(canSave(running, "Fix it"), false);
  assert.equal(messageLocked(running), true);
  // A changed count that arrives late doesn't replace the run's status.
  assert.equal(commitProjectReduce(running, { kind: "changes", count: 2 }).status, "Committing and pushing…");

  const landed: CommitProjectEvent = { kind: "result", result: result("A", PUSHED, "Committed and pushed abc1234 to main (M.A-T1).", "M.A-T1") };
  const done = commitProjectReduce(running, landed);
  assert.equal(done.status, "Committed and pushed abc1234 to main (M.A-T1).");
  assert.equal(saveLabel(done), "Close");
  assert.equal(canSave(done, ""), true);
  assert.equal(messageLocked(done), true);
  assert.equal(commitProjectReduce(done, { kind: "started" }), done);
});

void test("a failed commit leaves Save so the message can be fixed", () => {
  const running = commitProjectReduce(commitProjectStart(), { kind: "started" });
  const failed = commitProjectReduce(running, { kind: "result", result: result("A", FAILED, "git commit failed: hook", "M.A-T2", true) });
  assert.equal(failed.status, "git commit failed: hook (new ticket M.A-T2)");
  assert.equal(saveLabel(failed), "Save");
  assert.equal(messageLocked(failed), false);
  assert.equal(canSave(failed, "Fix it (M.A-T2)"), true);
  assert.equal(commitProjectReduce(failed, { kind: "started" }).running, true);
});

void test("nothing to do still finishes Commit project", () => {
  const done = commitProjectReduce(commitProjectStart(), { kind: "result", result: result("A", NOTHING_TO_DO, "Nothing to commit or push.") });
  assert.equal(saveLabel(done), "Close");
});

void test("Commit + push all's message is trimmed, or the default when blank", () => {
  assert.equal(commitAllMessage("  Tidy up \n"), "Tidy up");
  assert.equal(commitAllMessage("   "), null);
});

void test("new tickets are gathered from result lines", () => {
  assert.deepEqual(createdTickets("A: Committed and pushed abc to main (new ticket M.ORCH-T12)."), ["M.ORCH-T12"]);
  assert.deepEqual(createdTickets("new ticket UR-T3, new ticket M.TIX-T40"), ["UR-T3", "M.TIX-T40"]);
  assert.deepEqual(createdTickets("A: Committed and pushed abc to main (M.ORCH-T12)."), []);
  assert.deepEqual(createdTickets("renew ticket M.ORCH-T12"), []);
});

void test("a Commit + push all run shows each line, a blank line, the outcome and its new tickets", () => {
  const events: CommitAllEvent[] = [
    { kind: "started", message: null },
    { kind: "line", line: "A: Committed and pushed abc to main (new ticket M.A-T1)." },
    { kind: "line", line: "MindAttic.Tickets: Synced the ticket database (new ticket M.A-T1)." },
    { kind: "line", line: "B: Nothing to commit or push." },
  ];
  const running = events.reduce(commitAllReduce, commitAllStart());
  assert.equal(canCommitAll(running), false);
  assert.equal(commitAllLabel(running), "Commit + push all");
  const done = commitAllReduce(running, { kind: "done", exitCode: 0 });
  assert.deepEqual(done.lines, [
    "Committing every dirty project under the default message…",
    "A: Committed and pushed abc to main (new ticket M.A-T1).",
    "MindAttic.Tickets: Synced the ticket database (new ticket M.A-T1).",
    "B: Nothing to commit or push.",
    "",
    "Done: every project committed and pushed, or had nothing to commit.",
    "New tickets: M.A-T1",
  ]);
  assert.equal(commitAllLabel(done), "Close");
  assert.equal(canCommitAll(done), true);
});

void test("a Commit + push all run with failures says so", () => {
  const typed = commitAllReduce(commitAllStart(), { kind: "started", message: "Tidy up" });
  assert.deepEqual(typed.lines, ['Committing every dirty project as "Tidy up"…']);
  const failed = commitAllReduce(typed, { kind: "done", exitCode: 1 });
  assert.deepEqual(failed.lines.slice(1), ["", "Done, with failures: see the lines above."]);
  assert.equal(commitAllLabel(failed), "Close");

  const thrown = commitAllReduce(commitAllReduce(typed, { kind: "error", message: "host gone" }), { kind: "done", exitCode: 0 });
  assert.deepEqual(thrown.lines.slice(1), ["host gone", "", "Done, with failures: see the lines above."]);
});
