import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "../../MindAttic.Orchestrator.Electron/src/renderer/theme/orchestrator.css";
import { browserShell, createBridge } from "@mindattic/electron-react";
import { invoke } from "@tauri-apps/api/core";
import { getCurrentWindow } from "@tauri-apps/api/window";
import { mountOrchestrator } from "../../MindAttic.Orchestrator.Electron/src/renderer/mount";
import { setOrchestratorNative } from "../../MindAttic.Orchestrator.Electron/src/renderer/native";
import { tauriNative } from "./tauriNative";
import { tauriOpenStream } from "./tauriStreams";
import { tauriTransport } from "./tauriTransport";

// Tauri's entry (M.ORCH-T4162): the same renderer as Electron's main.tsx, with the kit's browserShell until the
// Tauri kit ships its ShellApi (M.COMP-T502) and the Bridge through the shell's relay, which holds UiHost's token (M.ORCH-T4168).
// The terminal page opens its stream with window.mindattic.openStream, which the shell answers here (M.ORCH-T4170).
(globalThis as { mindattic?: { readonly openStream: typeof tauriOpenStream } }).mindattic = { openStream: tauriOpenStream };
// M.ORCH-T4326: the Tauri webview refuses window.open, so the shell has no second window to offer.
const { openWindow: _refused, ...browser } = browserShell();
void mountOrchestrator({
  shell: {
    ...browser,
    capabilities: { ...browser.capabilities, secondaryWindows: false },
    // M.ORCH-T4330: the kit's openExternal is window.open too; the shell hands an http(s) address to the default browser.
    openExternal: (url) => void invoke<string | null>("open_external", { url }),
  },
  native: await tauriNative(setOrchestratorNative),
  // M.ORCH-T4299: a Tauri window does not follow document.title.
  title: { platform: "Tauri", apply: (title) => void getCurrentWindow().setTitle(title) },
  bridge: createBridge({ transport: tauriTransport(), role: "tauri" }),
});
