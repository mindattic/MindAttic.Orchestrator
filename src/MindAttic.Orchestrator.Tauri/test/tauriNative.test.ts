// Tauri's native calls (M.ORCH-T4165): each goes to its command of src-tauri/src/native.rs, and a call the shell
// reports off is left out, so its capability reads off. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { clearMocks, mockIPC } from "@tauri-apps/api/mocks";
import {
  capabilitiesOf,
  type HostInstruction,
  type NativeCapabilities,
  type OrchestratorNative,
} from "../../MindAttic.Orchestrator.Electron/src/renderer/native/OrchestratorNative.ts";
import { tauriNative } from "../src/tauriNative.ts";

const on: NativeCapabilities = { hostInstructions: true, desktopPin: true, timelapse: true, adminShell: true };
const off: NativeCapabilities = { hostInstructions: false, desktopPin: false, timelapse: false, adminShell: false };

type Answer = (payload: unknown) => unknown;

/** A shell whose commands answer from `answers`; resolves the calls it was sent, in order. */
function shell(can: NativeCapabilities, answers: Readonly<Record<string, Answer>> = {}) {
  (globalThis as { window?: unknown }).window ??= globalThis;
  const sent: { cmd: string; payload: unknown }[] = [];
  mockIPC((cmd, payload) => {
    sent.push({ cmd, payload });
    if (cmd === "native_capabilities") return can;
    const answer = answers[cmd];
    if (!answer) throw new Error(`${cmd} isn't a command`);
    return answer(payload);
  });
  return sent;
}

const neverLost = (): void => assert.fail("the capture wasn't lost");

test("the capabilities come from the shell at start", async () => {
  const sent = shell(on);
  const native = await tauriNative(neverLost);
  assert.deepEqual(sent, [{ cmd: "native_capabilities", payload: {} }]);
  assert.deepEqual(capabilitiesOf(native), on);
  clearMocks();
});

test("each call goes to its command", async () => {
  const instruction = { kind: "open", path: "C:\\plans\\a.md" } as unknown as HostInstruction;
  const sent = shell(on, {
    carry_out: () => "no such file",
    window_handle: () => "132456",
    open_admin_shell: () => null,
    capture_window: () => new Uint8Array([137, 80, 78, 71]).buffer,
  });
  const native = await tauriNative(neverLost);
  sent.length = 0;

  assert.equal(await native.carryOut?.(instruction), "no such file");
  assert.equal(await native.windowHandle?.(), "132456");
  assert.equal(await native.openAdminShell?.("powershell.exe", "D:\\Projects"), null);
  assert.equal(await native.captureWindow?.(), "iVBORw==");
  assert.deepEqual(sent, [
    { cmd: "carry_out", payload: { instruction } },
    { cmd: "window_handle", payload: {} },
    { cmd: "open_admin_shell", payload: { exe: "powershell.exe", root: "D:\\Projects" } },
    { cmd: "capture_window", payload: {} },
  ]);
  clearMocks();
});

test("a call the platform lacks is left out and its capability is off", async () => {
  shell(off);
  const native = await tauriNative(neverLost);
  assert.deepEqual(native, {});
  assert.deepEqual(capabilitiesOf(native), off);
  clearMocks();
});

test("each capability decides its own call", async () => {
  for (const key of Object.keys(on) as (keyof NativeCapabilities)[]) {
    shell({ ...off, [key]: true });
    assert.deepEqual(capabilitiesOf(await tauriNative(neverLost)), { ...off, [key]: true });
    clearMocks();
  }
});

test("the shell has no tray, so trayDaemon is left out", async () => {
  shell(on);
  assert.equal((await tauriNative(neverLost)).trayDaemon, undefined);
  clearMocks();
});

test("a capture that fails resolves null and hands back the calls without it", async () => {
  shell(on, {
    capture_window: () => {
      throw new Error("the webview can't capture");
    },
  });
  const lost: OrchestratorNative[] = [];
  const native = await tauriNative((remaining) => lost.push(remaining));

  assert.equal(await native.captureWindow?.(), null);
  assert.equal(lost.length, 1);
  assert.deepEqual(capabilitiesOf(lost[0]), { ...on, timelapse: false });
  clearMocks();
});
