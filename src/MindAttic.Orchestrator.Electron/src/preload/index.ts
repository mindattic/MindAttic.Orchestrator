import "@mindattic/electron-bridge/preload";
import { contextBridge, ipcRenderer } from "electron";
import { TERM_OPEN_CHANNEL, TERM_PORT_CHANNEL } from "../shared/termWire";

// M.ORCH-T3729: a terminal page asks Main for a session; its MessagePort comes back to the page by window.postMessage,
// the one way a port crosses from the preload's world to the page's.
contextBridge.exposeInMainWorld("orchestratorTerm", {
  open: (request: unknown): Promise<boolean> => ipcRenderer.invoke(TERM_OPEN_CHANNEL, request) as Promise<boolean>,
});

const page = globalThis as unknown as {
  postMessage(message: unknown, targetOrigin: string, transfer: readonly unknown[]): void;
};

ipcRenderer.on(TERM_PORT_CHANNEL, (event, message: { requestId?: unknown }) => {
  page.postMessage({ channel: TERM_PORT_CHANNEL, requestId: message.requestId }, "*", event.ports);
});
