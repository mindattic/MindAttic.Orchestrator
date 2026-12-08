// The renderer's entry (M.ORCH-T4158): a shell other than Electron mounts the app with its own ShellApi, native calls
// and Bridge, in place before the app's modules load. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { browserShell, platform, type Bridge } from "@mindattic/electron-react";
import { defineApp, type MountedApp, type ShellOptions } from "@mindattic/electron-shell";
import { mountOrchestrator, type OrchestratorParts } from "../src/renderer/mount.tsx";
import { nativeCapabilities, orchestratorNative } from "../src/renderer/native/index.ts";

const off = { hostInstructions: false, desktopPin: false, timelapse: false, adminShell: false };

function harness() {
  const steps: string[] = [];
  const app = defineApp({ name: "Fake", areas: [] });
  const seen: { root?: Element | string; options?: ShellOptions } = {};
  const mounted: MountedApp = { bridges: {}, unmount: () => undefined };
  const load = (): Promise<OrchestratorParts> => {
    steps.push(`load:${JSON.stringify(nativeCapabilities())}`);
    return Promise.resolve({
      app,
      frame: {},
      begin: () => steps.push("begin"),
      routeDeepLinks: (registry) => steps.push(registry === app.registry ? "links" : "links:other"),
    });
  };
  const mount = (given: unknown, root: Element | string, options?: ShellOptions): MountedApp => {
    steps.push(given === app ? "mount" : "mount:other");
    seen.root = root;
    if (options) seen.options = options;
    return mounted;
  };
  return { steps, seen, mounted, load, mount };
}

void test("mounts with the kit's browserShell and a fake Bridge, no window.mindattic present", async () => {
  assert.equal((globalThis as { window?: { mindattic?: unknown } }).window?.mindattic, undefined);
  const shell = browserShell();
  const bridge = { backend: "default" } as unknown as Bridge;
  const { steps, seen, mounted, load, mount } = harness();

  const result = await mountOrchestrator({ shell, bridge }, load, mount);

  assert.equal(result, mounted);
  assert.equal(platform(), shell);
  assert.equal(orchestratorNative(), undefined);
  assert.deepEqual(steps, [`load:${JSON.stringify(off)}`, "begin", "mount", "links"]);
  assert.equal(seen.root, "#root");
  const options = seen.options;
  assert.ok(options);
  assert.equal(options.bridge, bridge);
  assert.equal(options.deepLinks, false);
  assert.equal(options.role, undefined);
});

void test("the shell's native calls are in place before the app's modules load", async () => {
  const { steps, seen, load, mount } = harness();
  const native = { openAdminShell: () => Promise.resolve(null) };

  await mountOrchestrator({ shell: browserShell(), native, role: "tauri", root: "#app" }, load, mount);

  assert.equal(orchestratorNative(), native);
  assert.equal(steps[0], `load:${JSON.stringify({ ...off, adminShell: true })}`);
  assert.equal(seen.root, "#app");
  const options = seen.options;
  assert.ok(options);
  assert.equal(options.role, "tauri");
  assert.equal(options.bridge, undefined);
});
