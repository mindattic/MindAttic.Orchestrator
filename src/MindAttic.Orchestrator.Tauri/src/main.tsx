import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "../../MindAttic.Orchestrator.Electron/src/renderer/theme/orchestrator.css";
import { browserShell, createBridge } from "@mindattic/electron-react";
import { mountOrchestrator } from "../../MindAttic.Orchestrator.Electron/src/renderer/mount";
import { setOrchestratorNative } from "../../MindAttic.Orchestrator.Electron/src/renderer/native";
import { tauriNative } from "./tauriNative";
import { tauriOpenStream } from "./tauriStreams";
import { tauriTransport } from "./tauriTransport";

// Tauri's entry (M.ORCH-T4162): the same renderer as Electron's main.tsx, with the kit's browserShell until the
// Tauri kit ships its ShellApi (M.COMP-T502) and the Bridge through the shell's relay, which holds UiHost's token (M.ORCH-T4168).
// The terminal page opens its stream with window.mindattic.openStream, which the shell answers here (M.ORCH-T4170).
(globalThis as { mindattic?: { readonly openStream: typeof tauriOpenStream } }).mindattic = { openStream: tauriOpenStream };
void mountOrchestrator({
  shell: browserShell(),
  native: await tauriNative(setOrchestratorNative),
  bridge: createBridge({ transport: tauriTransport(), role: "tauri" }),
});
