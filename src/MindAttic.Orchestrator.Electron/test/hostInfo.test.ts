// host.info as the home page shows it (M.ORCH-T3649). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { describeHostInfo, hasCapability, hostShells, type HostInfo } from "../src/renderer/hostInfo.ts";

const info: HostInfo = { machine: "DESKTOP", nodeId: "", appVersion: "v884", build: "Release", uptimeSeconds: 60, capabilities: [], shells: [] };

void test("host.info shows the version and build", () => {
  assert.equal(describeHostInfo(info), "v884 · Release");
});

void test("an enrolled node adds its NodeId", () => {
  assert.equal(describeHostInfo({ ...info, nodeId: "1a2b" }), "v884 · Release · node 1a2b");
});

void test("hasCapability reads host.info's list (M.ORCH-T4644)", () => {
  assert.equal(hasCapability(undefined, "desktopPin"), false);
  assert.equal(hasCapability(info, "desktopPin"), false);
  assert.equal(hasCapability({ capabilities: ["desktopPin", "timelapse"] }, "desktopPin"), true);
  // An older UiHost sends no list: none, not a throw.
  assert.equal(hasCapability({} as HostInfo, "desktopPin"), false);
});

void test("hostShells reads host.info's shells, none from an older UiHost (M.ORCH-T4662)", () => {
  assert.deepEqual(hostShells(undefined), []);
  assert.deepEqual(hostShells({} as HostInfo), []);
  const shells = [{ name: "zsh", command: "/bin/zsh" }, { name: "bash", command: "/bin/bash" }];
  assert.deepEqual(hostShells({ shells }), shells);
});
