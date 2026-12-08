import "@mindattic/electron-bridge/preload";
import { contextBridge, ipcRenderer } from "electron";
import { HOST_INSTRUCTION_CHANNEL } from "../shared/hostInstruction";

// M.ORCH-T4031: window.orchestrator.carryOut hands a cmd.*'s HostInstruction to Main; it resolves why it couldn't, or null.
contextBridge.exposeInMainWorld("orchestrator", {
  carryOut: (instruction: unknown): Promise<string | null> => ipcRenderer.invoke(HOST_INSTRUCTION_CHANNEL, instruction),
});
