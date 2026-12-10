import { invoke } from "@tauri-apps/api/core";
import type { AppBuild } from "../../MindAttic.Orchestrator.Electron/src/shared/appBuild";
import type {
  NativeCapabilities,
  OrchestratorNative,
} from "../../MindAttic.Orchestrator.Electron/src/renderer/native/OrchestratorNative";

function base64Of(bytes: Uint8Array): string {
  let binary = "";
  for (let at = 0; at < bytes.length; at += 0x8000) binary += String.fromCharCode(...bytes.subarray(at, at + 0x8000));
  return btoa(binary);
}

/**
 * The Tauri shell's native calls, each a command of src-tauri/src/native.rs; a call the build doesn't answer is left
 * out. `captureLost` is told the calls that remain when capture_window fails: the webview can't capture.
 */
export async function tauriNative(captureLost: (remaining: OrchestratorNative) => void): Promise<OrchestratorNative> {
  const can = await invoke<NativeCapabilities>("native_capabilities");
  const calls: OrchestratorNative = {
    ...(can.hostInstructions && {
      carryOut: (instruction) => invoke<string | null>("carry_out", { instruction }),
    }),
    ...(can.desktopPin && { windowHandle: () => invoke<string | null>("window_handle") }),
    ...(can.adminShell && {
      openAdminShell: (exe, root) => invoke<string | null>("open_admin_shell", { exe, root }),
    }),
    // M.ORCH-T4173: the tray's daemon line and tooltip follow hostStats.daemonRunning (src-tauri/src/tray.rs).
    trayDaemon: (daemonRunning) => invoke<void>("tray_daemon", { daemonRunning }),
    // M.ORCH-T4621: the title bar and About show this build's own vN, stamped by scripts/version.mjs.
    appBuild: () => invoke<AppBuild>("app_build"),
  };
  if (!can.timelapse) return calls;
  return {
    ...calls,
    captureWindow: async () => {
      try {
        return base64Of(new Uint8Array(await invoke<ArrayBuffer>("capture_window")));
      } catch {
        captureLost(calls);
        return null;
      }
    },
  };
}
