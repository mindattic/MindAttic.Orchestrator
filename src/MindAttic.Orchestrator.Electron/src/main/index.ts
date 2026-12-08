import { createApp } from "@mindattic/electron-main";
import { serveTerminals } from "./termRelay";

// M.ORCH-T3650: UiHost is reused from its discovery file when its hello answers, else started detached; it outlives
// this app (UiHost exits itself after UiHostIdleExitMinutes with no client), and the kit restarts it with backoff.
// M.ORCH-T4019: the kit finds the exe: MINDATTIC_UIHOST_EXE alone when set, else the installed <app>/../UiHost, the
// release's resources/backend, then (unpackaged only) UiHost's bin, Debug first under dev and Release first otherwise.
void createApp({
  name: "orchestrator",
  title: "MindAttic Orchestrator",
  protocol: "orchestrator",
  bridgeRole: "electron",
  // M.ORCH-T3729: the terminal page copies a selection and pastes with Shift+Insert.
  permissions: ["clipboard-read", "clipboard-sanitized-write"],
  backend: {
    appName: "MindAttic.Orchestrator",
    exeEnv: "MINDATTIC_UIHOST_EXE",
    installFolder: "UiHost",
    devPath: "../MindAttic.Orchestrator.UiHost/bin/{configuration}/net10.0-windows/MindAttic.Orchestrator.UiHost.exe",
    outlivesUi: true,
  },
}).then((orchestrator) => {
  if (orchestrator) serveTerminals({ origin: orchestrator.origin, backend: orchestrator.backend });
});
