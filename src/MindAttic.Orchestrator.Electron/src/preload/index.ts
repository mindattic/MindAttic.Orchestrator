import "@mindattic/electron-bridge/preload";
import { contextBridge, ipcRenderer } from "electron";
import { HOST_INSTRUCTION_CHANNEL } from "../shared/hostInstruction";
import { CAPTURE_WINDOW_CHANNEL } from "../shared/timelapse";
import { WINDOW_HANDLE_CHANNEL } from "../shared/windowHandle";

// M.ORCH-T4031: window.orchestrator.carryOut hands a cmd.*'s HostInstruction to Main; it resolves why it couldn't, or null.
contextBridge.exposeInMainWorld("orchestrator", {
  carryOut: (instruction: unknown): Promise<string | null> => ipcRenderer.invoke(HOST_INSTRUCTION_CHANNEL, instruction),
  // M.ORCH-T4066: Main's window handle for cmd.desktop.pin.
  windowHandle: (): Promise<string | null> => ipcRenderer.invoke(WINDOW_HANDLE_CHANNEL),
  // M.ORCH-T4068: Main's capture of the window for cmd.timelapse.frame.
  captureWindow: (): Promise<string | null> => ipcRenderer.invoke(CAPTURE_WINDOW_CHANNEL),
});
