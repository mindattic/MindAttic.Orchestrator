// The Shells menu's TermHost shells and New CLI's Shell pick off Windows (M.ORCH-T4663). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { hostShellParams, withHostShells } from "../src/renderer/app/hostShells.ts";
import { newCliParams, formProblem } from "../src/renderer/dialogs/newCli.ts";
import { listedShells, type HostInfo } from "../src/renderer/hostInfo.ts";

const zsh = { name: "zsh", command: "/bin/zsh" };
const shellsMenu = { label: "Shells", submenu: [{ id: "orchestrator.daemon.restart", label: "Restart Daemon" }] };

void test("only whole Unix paths are listed, so Windows keeps its admin shells", () => {
  assert.deepEqual(listedShells({ shells: [{ name: "cmd.exe", command: "cmd.exe" }, zsh] }), [zsh]);
  assert.deepEqual(listedShells({} as HostInfo), []);
});

void test("the shells go ahead of Restart Daemon, and the menu is as it was with none", () => {
  assert.deepEqual(withHostShells(shellsMenu, [zsh]).submenu, [
    { id: "orchestrator.shell.host.zsh", label: "zsh", toolTip: "/bin/zsh" },
    { type: "separator" },
    { id: "orchestrator.daemon.restart", label: "Restart Daemon" },
  ]);
  assert.equal(withHostShells(shellsMenu, []), shellsMenu);
});

void test("a shell runs its command in the folder, titled its name; New CLI needs only a repo for it", () => {
  assert.deepEqual(hostShellParams(zsh, "/home/me/Projects"), { login: "", repo: "/home/me/Projects", commandLine: "/bin/zsh", title: "zsh" });
  const form = { login: "", provider: "Claude", model: "", repo: " Repo ", kind: "terminal" as const, elevated: false, shell: zsh };
  assert.deepEqual(newCliParams(form), { login: "", repo: "Repo", commandLine: "/bin/zsh", title: "zsh" });
  assert.equal(formProblem(form, []), undefined);
  assert.equal(formProblem({ ...form, repo: "" }, []), "Pick a repo, or type a folder's full path.");
});
