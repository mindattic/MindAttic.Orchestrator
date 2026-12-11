import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "../../MindAttic.Orchestrator.Electron/src/renderer/theme/orchestrator.css";
import { createBridge } from "@mindattic/electron-react";
import { setWindowTitle, tauriShell } from "@mindattic/tauri-shell";
import { mountOrchestrator } from "../../MindAttic.Orchestrator.Electron/src/renderer/mount";
import { setOrchestratorNative } from "../../MindAttic.Orchestrator.Electron/src/renderer/native";
import { withDeepLinks } from "./tauriDeepLinks";
import { tauriNative } from "./tauriNative";
import { tauriOpenStream } from "./tauriStreams";
import { tauriBridgeFor, tauriTransport } from "./tauriTransport";

// Tauri's entry (M.ORCH-T4162): the same renderer as Electron's main.tsx, with the Tauri kit's ShellApi (M.ORCH-T4351)
// and the Bridge through the shell's relay, which holds UiHost's token (M.ORCH-T4168).
// The terminal page opens its stream with window.mindattic.openStream, which the shell answers here (M.ORCH-T4170), and
// the chat pages reach ChatHost through window.mindattic.bridgeFor("chat") (M.ORCH-T4721).
(
  globalThis as {
    mindattic?: { readonly openStream: typeof tauriOpenStream; readonly bridgeFor: typeof tauriBridgeFor };
  }
).mindattic = { openStream: tauriOpenStream, bridgeFor: tauriBridgeFor };
// M.ORCH-T4171: orchestrator:// links, the start's and each a second start hands over, route as in Electron.
const shell = withDeepLinks(await tauriShell());
void mountOrchestrator({
  shell,
  native: await tauriNative(setOrchestratorNative),
  // M.ORCH-T4299: a Tauri window does not follow document.title.
  title: { platform: "Tauri", apply: (title) => void setWindowTitle(title) },
  bridge: createBridge({ transport: tauriTransport(), role: "tauri" }),
});
