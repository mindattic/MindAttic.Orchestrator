// Main carrying out a cmd.*'s HostInstruction (M.ORCH-T4031): each kind reaches its handler, nothing else starts. Run only
// when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { carryOutInstruction, type HostActions } from "../src/shared/hostInstruction.ts";

const tickets = "R:\\Apps\\MindAttic.Tickets\\MindAttic.Tickets.Desktop.exe";

function recorder(openError = "") {
  const calls: string[] = [];
  const actions: HostActions = {
    openPath: (path) => {
      calls.push(`open ${path}`);
      return Promise.resolve(openError);
    },
    showItemInFolder: (path) => calls.push(`reveal ${path}`),
    start: (program, args) => calls.push(`start ${program} ${args.join(" ")}`),
  };
  return { calls, actions };
}

void test("openFile opens the file and revealFile shows it in its folder", async () => {
  const { calls, actions } = recorder();
  assert.equal(await carryOutInstruction({ kind: "openFile", target: "D:\\plans\\a.md" }, actions), undefined);
  assert.equal(await carryOutInstruction({ kind: "revealFile", target: "D:\\plans\\a.md" }, actions), undefined);
  assert.deepEqual(calls, ["open D:\\plans\\a.md", "reveal D:\\plans\\a.md"]);
});

void test("the ticket kinds start Tickets Desktop with what Core gave", async () => {
  const { calls, actions } = recorder();
  for (const [kind, args] of [
    ["openTicket", ["--root", "D:\\ws", "--ticket", "M.ORCH-T1"]],
    ["openTicketsApp", ["--root", "D:\\ws"]],
    ["openRoadmap", ["--root", "D:\\ws", "--roadmap"]],
  ] as const) {
    assert.equal(await carryOutInstruction({ kind, target: "", launch: { program: tickets, arguments: args } }, actions), undefined);
  }
  assert.deepEqual(calls, [
    `start ${tickets} --root D:\\ws --ticket M.ORCH-T1`,
    `start ${tickets} --root D:\\ws`,
    `start ${tickets} --root D:\\ws --roadmap`,
  ]);
});

void test("refuses relative paths, other programs, a missing launch and kinds Electron doesn't run", async () => {
  const { calls, actions } = recorder();
  assert.match((await carryOutInstruction({ kind: "openFile", target: "a.md" }, actions)) ?? "", /whole path/);
  const other = { program: "C:\\Windows\\System32\\cmd.exe", arguments: [] };
  assert.ok(await carryOutInstruction({ kind: "openTicket", target: "M.ORCH-T1", launch: other }, actions));
  assert.ok(await carryOutInstruction({ kind: "openRoadmap", target: "" }, actions));
  assert.ok(await carryOutInstruction({ kind: "showCommitAll", target: "" }, actions));
  assert.ok(await carryOutInstruction("openFile", actions));
  assert.deepEqual(calls, []);
});

void test("a file that wouldn't open says why", async () => {
  const { actions } = recorder("No application is associated");
  assert.equal(await carryOutInstruction({ kind: "openFile", target: "D:\\a.xyz" }, actions), "No application is associated");
});
