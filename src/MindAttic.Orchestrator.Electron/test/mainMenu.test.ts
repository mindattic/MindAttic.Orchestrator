// About's version, the disabled items' reasons and the admin shells (M.ORCH-T3747); the menu bar itself is e2e/mainMenu.spec.ts. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { adminShellCommand, workspaceRootOf } from "../src/shared/adminShell.ts";
import { aboutVersion, pendingReasons } from "../src/renderer/app/mainMenu.tsx";

void test("every disabled item's reason names what it waits on", () => {
  for (const reason of Object.values(pendingReasons)) assert.match(reason, /\.$/);
  assert.match(pendingReasons.teamWall, /M\.ORCH-T3738/);
  assert.equal("quickLoadAll" in pendingReasons, false);
  assert.equal("quickSaveAll" in pendingReasons, false);
  assert.equal("vault" in pendingReasons, false);
  assert.equal("projectSettings" in pendingReasons, false);
});

void test("About shows the version and the build as WPF's AboutText", () => {
  assert.equal(aboutVersion({ appVersion: "v884", build: "Release" }), "v884 (Release)");
  assert.equal(aboutVersion({ appVersion: "v12", build: "Debug" }), "v12 (Debug)");
  assert.equal(aboutVersion(undefined), undefined);
});

void test("an admin shell starts elevated and changes to the root itself", () => {
  const cmd = adminShellCommand("cmd.exe", "D:\\Projects\\MindAttic");
  assert.equal(cmd, `Start-Process -FilePath 'cmd.exe' -Verb RunAs -ArgumentList '/k cd /d "D:\\Projects\\MindAttic"'`);
  const ps = adminShellCommand("powershell.exe", "D:\\O'Brien");
  assert.equal(
    ps,
    `Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList '-NoExit -Command "Set-Location -LiteralPath ''D:\\O''''Brien''"'`,
  );
});

void test("only the two shells, in a whole path, are started", () => {
  assert.equal(adminShellCommand("notepad.exe", "D:\\Projects"), undefined);
  assert.equal(adminShellCommand("cmd.exe", "relative\\path"), undefined);
  assert.equal(adminShellCommand("cmd.exe", 42), undefined);
});

void test("the workspace root is the folder most repos sit in", () => {
  assert.equal(
    workspaceRootOf(["D:\\Projects\\MindAttic\\A", "D:\\Projects\\MindAttic\\B", "E:\\Other\\C"]),
    "D:\\Projects\\MindAttic",
  );
  assert.equal(workspaceRootOf([]), undefined);
});
