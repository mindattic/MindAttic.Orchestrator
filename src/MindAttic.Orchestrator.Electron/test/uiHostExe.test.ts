// Where Electron main looks for UiHost (M.ORCH-T3650). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { join, resolve } from "node:path";
import { test } from "node:test";
import { findUiHostExe, UIHOST_EXE_NAME, uiHostExeCandidates, type UiHostLocation } from "../src/main/uiHostExe.ts";

const appPath = resolve("/repo/src/MindAttic.Orchestrator.Electron");
const installed = resolve("/apps/MindAttic.Orchestrator/Electron");
const location: UiHostLocation = {
  env: {},
  execPath: join(installed, "MindAttic.Orchestrator.Electron.exe"),
  appPath,
  resourcesPath: join(installed, "resources"),
  isPackaged: false,
};

const besideApp = join(installed, "..", "UiHost", UIHOST_EXE_NAME);
const inResources = join(installed, "resources", "backend", UIHOST_EXE_NAME);
const bin = (configuration: string) =>
  resolve(appPath, "..", "MindAttic.Orchestrator.UiHost", "bin", configuration, "net10.0-windows", UIHOST_EXE_NAME);

void test("MINDATTIC_UIHOST_EXE is the only place searched when set", () => {
  const exe = resolve("/custom/UiHost.exe");
  assert.deepEqual(uiHostExeCandidates({ ...location, env: { MINDATTIC_UIHOST_EXE: exe } }), [exe]);
});

void test("the installed UiHost beside the app comes before the dev bin", () => {
  assert.deepEqual(uiHostExeCandidates({ ...location, env: { NODE_ENV: "development" } }), [
    besideApp,
    inResources,
    bin("Debug"),
    bin("Release"),
  ]);
});

void test("outside dev the Release bin is searched first", () => {
  assert.deepEqual(uiHostExeCandidates(location).slice(2), [bin("Release"), bin("Debug")]);
});

void test("a packaged app never searches the dev bin", () => {
  assert.deepEqual(uiHostExeCandidates({ ...location, isPackaged: true }), [besideApp, inResources]);
});

void test("the first existing candidate wins, and none found is undefined", () => {
  const dev = { ...location, env: { NODE_ENV: "development" } };
  assert.equal(
    findUiHostExe(dev, (path) => path === bin("Release") || path === bin("Debug")),
    bin("Debug"),
  );
  assert.equal(
    findUiHostExe(dev, () => false),
    undefined,
  );
});
