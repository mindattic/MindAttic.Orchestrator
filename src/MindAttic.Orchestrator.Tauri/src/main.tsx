import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "../../MindAttic.Orchestrator.Electron/src/renderer/theme/orchestrator.css";
import { createBridge } from "@mindattic/electron-react";
import { setWindowTitle, tauriShell } from "@mindattic/tauri-shell";
import { invoke } from "@tauri-apps/api/core";
import { mountOrchestrator } from "../../MindAttic.Orchestrator.Electron/src/renderer/mount";
import { setOrchestratorNative } from "../../MindAttic.Orchestrator.Electron/src/renderer/native";
import { tauriNative } from "./tauriNative";
import { tauriOpenStream } from "./tauriStreams";
import { tauriTransport } from "./tauriTransport";

// Tauri's entry (M.ORCH-T4162): the same renderer as Electron's main.tsx, with the Tauri kit's ShellApi (M.ORCH-T4351)
// and the Bridge through the shell's relay, which holds UiHost's token (M.ORCH-T4168).
// The terminal page opens its stream with window.mindattic.openStream, which the shell answers here (M.ORCH-T4170).
(globalThis as { mindattic?: { readonly openStream: typeof tauriOpenStream } }).mindattic = { openStream: tauriOpenStream };
const shell = await tauriShell();
void mountOrchestrator({
  shell: {
    ...shell,
    // M.ORCH-T4330: the kit's openExternal is window.open, which the Tauri webview refuses; the shell hands an
    // http(s) address to the default browser.
    openExternal: (url) => void invoke<string | null>("open_external", { url }),
  },
  native: await tauriNative(setOrchestratorNative),
  // M.ORCH-T4299: a Tauri window does not follow document.title.
  title: { platform: "Tauri", apply: (title) => void setWindowTitle(title) },
  bridge: createBridge({ transport: tauriTransport(), role: "tauri" }),
});
