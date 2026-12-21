import "@mindattic/electron-bridge/preload";
import { contextBridge, ipcRenderer } from "electron";
import { ADMIN_SHELL_CHANNEL } from "../shared/adminShell";
import { APP_BUILD_CHANNEL, APP_EXIT_CHANNEL, type AppBuild } from "../shared/appBuild";
import {
  ARRANGE_CLOSE_CHANNEL,
  ARRANGE_DONE_CHANNEL,
  ARRANGE_INPUT_EVENT,
  ARRANGE_OPEN_CHANNEL,
  ARRANGE_PICKED_EVENT,
  ARRANGE_READY_CHANNEL,
  ARRANGE_RELEASE_CHANNEL,
  ARRANGE_RESIZE_CHANNEL,
  ARRANGE_SESSION_EVENT,
  ARRANGE_WARM_CHANNEL,
  type GridSize,
  type PickerInput,
  type PickerOpen,
  type PickerSession,
} from "../shared/arrangePicker";
import { DOCK_LEFT_CHANNEL } from "../shared/dock";
import { SLIDE_SETTINGS_GET_CHANNEL, SLIDE_SETTINGS_SET_CHANNEL, type SlideSettings } from "../shared/slide";
import { HOST_INSTRUCTION_CHANNEL } from "../shared/hostInstruction";
import { TERMINAL_SCHEMES_CHANNEL, type TerminalScheme } from "../shared/terminalScheme";
import { CAPTURE_WINDOW_CHANNEL } from "../shared/timelapse";
import { TRAY_DAEMON_CHANNEL, TRAY_WAITING_CHANNEL } from "../shared/tray";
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
  // M.ORCH-T5130: how many CLIs wait on you, for the tray's tooltip.
  trayWaiting: (count: number): Promise<void> => ipcRenderer.invoke(TRAY_WAITING_CHANNEL, count),
  // M.ORCH-T4566: this app's own vN and build for About.
  appBuild: (): Promise<AppBuild> => ipcRenderer.invoke(APP_BUILD_CHANNEL),
  exitApp: (): Promise<void> => ipcRenderer.invoke(APP_EXIT_CHANNEL),
  // M.ORCH-T5028: Windows Terminal's colour schemes for the CLIProxy.
  terminalSchemes: (): Promise<TerminalScheme[]> => ipcRenderer.invoke(TERMINAL_SCHEMES_CHANNEL),
  // M.ORCH-T5113: the window docked to its screen's left edge, full height.
  dockLeft: (): Promise<void> => ipcRenderer.invoke(DOCK_LEFT_CHANNEL),
  // M.ORCH-T5128: the slide-in sidebar's settings (slide.json), read and changed from its Slide-in settings.
  slideSettings: (): Promise<SlideSettings> => ipcRenderer.invoke(SLIDE_SETTINGS_GET_CHANNEL),
  setSlideSettings: (change: Partial<SlideSettings>): Promise<SlideSettings> =>
    ipcRenderer.invoke(SLIDE_SETTINGS_SET_CHANNEL, change),
  // M.ORCH-T5216: the Arrange picker's own window; the sidebar opens, releases and closes it and hears the pick.
  openArrangePicker: (open: PickerOpen): Promise<void> => ipcRenderer.invoke(ARRANGE_OPEN_CHANNEL, open),
  warmArrangePicker: (): Promise<void> => ipcRenderer.invoke(ARRANGE_WARM_CHANNEL),
  releaseArrangePicker: (): Promise<void> => ipcRenderer.invoke(ARRANGE_RELEASE_CHANNEL),
  closeArrangePicker: (): Promise<void> => ipcRenderer.invoke(ARRANGE_CLOSE_CHANNEL),
  onArrangePicked: (listener: (size: GridSize | null) => void): (() => void) => {
    const handler = (_event: Electron.IpcRendererEvent, size: GridSize | null) => {
      listener(size);
    };
    ipcRenderer.on(ARRANGE_PICKED_EVENT, handler);
    return () => {
      ipcRenderer.removeListener(ARRANGE_PICKED_EVENT, handler);
    };
  },
  // The picker page's side: its size, its pick, and the input of a drag the sidebar holds.
  resizeArrangePicker: (session: number, size: { width: number; height: number }): Promise<void> =>
    ipcRenderer.invoke(ARRANGE_RESIZE_CHANNEL, session, size),
  arrangePickerDone: (session: number, size: GridSize | null): Promise<void> =>
    ipcRenderer.invoke(ARRANGE_DONE_CHANNEL, session, size),
  onArrangePickerInput: (listener: (input: PickerInput) => void): (() => void) => {
    const handler = (_event: Electron.IpcRendererEvent, input: PickerInput) => {
      listener(input);
    };
    ipcRenderer.on(ARRANGE_INPUT_EVENT, handler);
    return () => {
      ipcRenderer.removeListener(ARRANGE_INPUT_EVENT, handler);
    };
  },
  arrangePickerReady: (): Promise<void> => ipcRenderer.invoke(ARRANGE_READY_CHANNEL),
  onArrangePickerSession: (listener: (session: PickerSession) => void): (() => void) => {
    const handler = (_event: Electron.IpcRendererEvent, session: PickerSession) => {
      listener(session);
    };
    ipcRenderer.on(ARRANGE_SESSION_EVENT, handler);
    return () => {
      ipcRenderer.removeListener(ARRANGE_SESSION_EVENT, handler);
    };
  },
});
