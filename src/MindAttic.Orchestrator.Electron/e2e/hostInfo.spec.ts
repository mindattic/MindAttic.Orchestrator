// host.info reaches the home page and the status bar live from the backend (M.ORCH-T3720). Run only when the owner
// asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";
import type { HostInfo } from "../src/renderer/hostInfo.ts";

const info: HostInfo = { machine: "DESKTOP", nodeId: "", appVersion: "v884", build: "Release", uptimeSeconds: 60, capabilities: [], shells: [] };

test.use({ appPath: ".", appName: "Orchestrator", fakeHostOptions: { state: { "host.info": info } } });

test("the home page and status bar show host.info", async ({ window }) => {
  await expect(window.getByText("DESKTOP")).toBeVisible();
  await expect(window.getByTestId("host-info-status")).toHaveText("v884 · Release");
  await expect(window.getByTestId("host-info-status")).toHaveAttribute("title", "DESKTOP");
});

test("a host.info change updates both", async ({ window, fakeHost }) => {
  await expect(window.getByTestId("host-info-status")).toHaveText("v884 · Release");
  fakeHost.setState("host.info", { ...info, machine: "LAPTOP", nodeId: "1a2b", appVersion: "v885", build: "Debug" });
  await expect(window.getByText("LAPTOP")).toBeVisible();
  await expect(window.getByTestId("host-info-status")).toHaveText("v885 · Debug · node 1a2b");
});
