import "@mindattic/electron-bridge/preload";
import { contextBridge, ipcRenderer } from "electron";
import { ADMIN_SHELL_CHANNEL } from "../shared/adminShell";
import { APP_BUILD_CHANNEL, type AppBuild } from "../shared/appBuild";
import { HOST_INSTRUCTION_CHANNEL } from "../shared/hostInstruction";
import { CAPTURE_WINDOW_CHANNEL } from "../shared/timelapse";
import { TRAY_DAEMON_CHANNEL } from "../shared/tray";
import { WINDOW_HANDLE_CHANNEL } from "../shared/windowHandle";

// M.ORCH-T4031: window.orchestrator.carryOut hands a cmd.*'s HostInstruction to Main; it resolves why it couldn't, or null.
contextBridge.exposeInMainWorld("orchestrator", {
  carryOut: (instruction: unknown): Promise<string | null> => ipcRenderer.invoke(HOST_INSTRUCTION_CHANNEL, instruction),
  // M.ORCH-T4066: Main's window handle for cmd.desktop.pin.
  windowHandle: (): Promise<string | null> => ipcRenderer.invoke(WINDOW_HANDLE_CHANNEL),
  // M.ORCH-T4068: Main's capture of the window for cmd.timelapse.frame.
  captureWindow: (): Promise<string | null> => ipcRenderer.invoke(CAPTURE_WINDOW_CHANNEL),
  // M.ORCH-T3747: Shells > Command Prompt or PowerShell (Admin).
  openAdminShell: (exe: string, root: string): Promise<string | null> =>
    ipcRenderer.invoke(ADMIN_SHELL_CHANNEL, exe, root),
  // M.ORCH-T4288: hostStats.daemonRunning for the tray's dot, tooltip and Daemon line.
  trayDaemon: (daemonRunning: boolean | null): Promise<void> => ipcRenderer.invoke(TRAY_DAEMON_CHANNEL, daemonRunning),
  // M.ORCH-T4566: this app's own vN and build for About.
  appBuild: (): Promise<AppBuild> => ipcRenderer.invoke(APP_BUILD_CHANNEL),
});
