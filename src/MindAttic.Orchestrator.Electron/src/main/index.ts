import { createApp } from "@mindattic/electron-main";
import { app } from "electron";
import { findUiHostExe, UIHOST_EXE_NAME, uiHostExeCandidates, type UiHostLocation } from "./uiHostExe.js";

const location: UiHostLocation = {
  env: process.env,
  execPath: process.execPath,
  appPath: app.getAppPath(),
  resourcesPath: process.resourcesPath,
  isPackaged: app.isPackaged,
};
const exe = findUiHostExe(location);

// M.ORCH-T3650: UiHost is reused from its discovery file when its hello answers, else started detached; it outlives
// this app (UiHost exits itself after UiHostIdleExitMinutes with no client), and the kit restarts it with backoff.
const orchestrator = await createApp({
  name: "orchestrator",
  title: "MindAttic Orchestrator",
  protocol: "orchestrator",
  bridgeRole: "electron",
  backend: {
    appName: "MindAttic.Orchestrator",
    ...(exe ? { exe } : { exeName: UIHOST_EXE_NAME }),
    outlivesUi: true,
  },
});

if (!exe) {
  orchestrator?.logger.warn("backend", `UiHost was not found. Searched: ${uiHostExeCandidates(location).join("; ")}`);
}
