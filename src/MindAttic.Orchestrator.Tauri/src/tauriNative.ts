import { invoke } from "@tauri-apps/api/core";
import { getCurrentWebview } from "@tauri-apps/api/webview";
import { imageMaxBytes } from "../../MindAttic.Orchestrator.Electron/src/renderer/chat/composer/attachments";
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

/** The image types the composer reads, by extension; any other dropped file goes by its path. */
const imageTypes: Readonly<Record<string, string>> = { png: "image/png", jpg: "image/jpeg", jpeg: "image/jpeg", gif: "image/gif", webp: "image/webp" };

/** Each dropped File's path, for droppedPaths. */
const dropPaths = new WeakMap<File, string>();

/** A File for the dropped `path`: an image the composer takes holds its bytes, read by dropped_image; any other is empty. */
async function droppedFile(path: string): Promise<File> {
  const name = path.slice(Math.max(path.lastIndexOf("\\"), path.lastIndexOf("/")) + 1);
  const type = imageTypes[name.slice(name.lastIndexOf(".") + 1).toLowerCase()];
  let file = new File([], name);
  if (type) {
    try {
      file = new File([await invoke<ArrayBuffer>("dropped_image", { path, maxBytes: imageMaxBytes })], name, { type });
    } catch (error) {
      // Too large: an image File reporting its real size, so the composer refuses it as it does in every app (M.ORCH-T4806);
      // its bytes are never read. Unreadable: it goes by its path.
      const size = /too large: (\d+) bytes/.exec(String(error))?.[1];
      if (size !== undefined) {
        file = new File([], name, { type });
        Object.defineProperty(file, "size", { value: Number(size) });
      }
    }
  }
  dropPaths.set(file, path);
  return file;
}

/**
 * M.ORCH-T4805: Tauri's own drag-drop takes a file drop from the page on Windows, so its paths come from the webview's drop
 * event, and the page gets the drop it missed: a drop event at the element under the cursor, holding a File per path.
 */
function forwardDrops(): void {
  void getCurrentWebview().onDragDropEvent(({ payload }) => {
    if (payload.type !== "drop" || payload.paths.length === 0) return;
    const { x, y } = payload.position.toLogical(window.devicePixelRatio);
    void Promise.all(payload.paths.map(droppedFile)).then((files) => {
      const target = document.elementFromPoint(x, y);
      if (!target) return;
      const dataTransfer = new DataTransfer();
      for (const file of files) dataTransfer.items.add(file);
      target.dispatchEvent(new DragEvent("drop", { bubbles: true, cancelable: true, composed: true, clientX: x, clientY: y, dataTransfer }));
    });
  });
}

/**
 * The Tauri shell's native calls, each a command of src-tauri/src/native.rs; a call the build doesn't answer is left
 * out. `captureLost` is told the calls that remain when capture_window fails: the webview can't capture.
 */
export async function tauriNative(captureLost: (remaining: OrchestratorNative) => void): Promise<OrchestratorNative> {
  const can = await invoke<NativeCapabilities>("native_capabilities");
  forwardDrops();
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
    droppedPaths: async (files) => files.map((file) => dropPaths.get(file)),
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
