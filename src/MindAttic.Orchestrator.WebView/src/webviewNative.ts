import { invokeApp } from "@mindattic/webview2-shell";
import type { AppBuild } from "../../MindAttic.Orchestrator.Electron/src/shared/appBuild";
import type {
  NativeCapabilities,
  OrchestratorNative,
} from "../../MindAttic.Orchestrator.Electron/src/renderer/native/OrchestratorNative";

interface HostCapabilities extends NativeCapabilities {
  readonly trayDaemon: boolean;
  readonly appBuild: boolean;
  readonly droppedPaths?: boolean;
}

interface WebViewPost {
  readonly postMessageWithAdditionalObjects?: (message: unknown, objects: readonly File[]) => void;
}

/**
 * The paths of dropped files (M.ORCH-T4607): WebView2 gives a File's path only to the host, so the files go to it with a
 * nonce through postMessageWithAdditionalObjects, and dropped_paths takes back what it read for that nonce.
 */
async function droppedPaths(files: readonly File[]): Promise<readonly (string | undefined)[]> {
  const webview = (globalThis as { readonly chrome?: { readonly webview?: WebViewPost } }).chrome?.webview;
  if (!webview?.postMessageWithAdditionalObjects || files.length === 0) return files.map(() => undefined);
  const nonce = crypto.randomUUID();
  webview.postMessageWithAdditionalObjects({ orchestratorDrop: nonce }, files);
  return invokeApp<string[]>("dropped_paths", { nonce });
}

/**
 * The WebView2 host's native calls (M.ORCH-T4585), each an app verb of MindAttic.Orchestrator.WebShell; a call the host
 * doesn't answer is left out. `captureLost` is told the calls that remain when capture_window fails: the webview can't
 * capture.
 */
export async function webviewNative(captureLost: (remaining: OrchestratorNative) => void): Promise<OrchestratorNative> {
  const can = await invokeApp<HostCapabilities>("native_capabilities");
  const calls: OrchestratorNative = {
    ...(can.hostInstructions && {
      carryOut: (instruction) => invokeApp<string | null>("carry_out", { instruction }),
    }),
    ...(can.desktopPin && { windowHandle: () => invokeApp<string | null>("window_handle") }),
    ...(can.adminShell && {
      openAdminShell: (exe, root) => invokeApp<string | null>("open_admin_shell", { exe, root }),
    }),
    ...(can.trayDaemon && {
      trayDaemon: async (daemonRunning) => void (await invokeApp("tray_daemon", { daemonRunning })),
    }),
    ...(can.appBuild && { appBuild: () => invokeApp<AppBuild>("app_build") }),
    ...(can.droppedPaths && { droppedPaths }),
  };
  if (!can.timelapse) return calls;
  return {
    ...calls,
    captureWindow: async () => {
      try {
        return await invokeApp<string>("capture_window");
      } catch {
        captureLost(calls);
        return null;
      }
    },
  };
}
