import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "../../MindAttic.Orchestrator.Electron/src/renderer/theme/orchestrator.css";
import { browserShell } from "@mindattic/electron-react";
import { mountOrchestrator } from "../../MindAttic.Orchestrator.Electron/src/renderer/mount";
import { setOrchestratorNative } from "../../MindAttic.Orchestrator.Electron/src/renderer/native";
import { tauriNative } from "./tauriNative";

// Tauri's entry (M.ORCH-T4162): the same renderer as Electron's main.tsx, with the kit's browserShell until the
// Tauri kit ships its ShellApi (M.COMP-T502) and no way to UiHost until the shell relays /ui (M.ORCH-T4168).
void mountOrchestrator({
  shell: browserShell(),
  native: await tauriNative(setOrchestratorNative),
  role: "tauri",
});
