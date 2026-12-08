import { senderWindow, type BackendSupervisor } from "@mindattic/electron-main";
import { ipcMain, MessageChannelMain, type MessagePortMain } from "electron";
import {
  chunkBytes,
  readOpenRequest,
  TERM_MAX_MESSAGE_BYTES,
  TERM_OPEN_CHANNEL,
  TERM_PATH,
  TERM_PORT_CHANNEL,
  TermCloseCode,
  type TermClosed,
  type TermOpenRequest,
} from "../shared/termWire";

export interface TermRelayOptions {
  /** The renderer's origin: only its main frame may open a terminal. */
  readonly origin: string;
  /** UiHost's supervisor: its port and launch token, read per connection so a restarted UiHost is found. */
  readonly backend: BackendSupervisor | undefined;
}

/**
 * Serves the renderer's terminal pages (M.ORCH-T3729): each open request gets its own /term socket to UiHost, opened
 * here with the launch token, and a MessagePort that carries the socket's messages both ways. The kit's socket relay
 * carries only the Bridge's text frames and adds the token to session.hello, so /term's binary stream and its own
 * first frame are relayed here.
 */
export function serveTerminals({ origin, backend }: TermRelayOptions): void {
  ipcMain.handle(TERM_OPEN_CHANNEL, (event, value: unknown) => {
    senderWindow(event, origin);
    const request = readOpenRequest(value);
    if (!request) throw new Error("A terminal open request needs a requestId, a sessionId, cols and rows.");
    const { port1, port2 } = new MessageChannelMain();
    relay(port1, request, backend);
    event.sender.postMessage(TERM_PORT_CHANNEL, { requestId: request.requestId }, [port2]);
    return true;
  });
}

function relay(port: MessagePortMain, request: TermOpenRequest, backend: BackendSupervisor | undefined): void {
  let done = false;
  const finish = (code: number, reason: string) => {
    if (done) return;
    done = true;
    const closed: TermClosed = { type: "closed", code, reason };
    port.postMessage(closed);
    port.close();
  };

  const token = backend?.token();
  if (!backend || !token) {
    port.start();
    finish(TermCloseCode.backendDown, "The backend isn't running yet.");
    return;
  }

  const socket = new WebSocket(`ws://127.0.0.1:${String(backend.target().port)}${TERM_PATH}`);
  socket.binaryType = "arraybuffer";
  const held: (string | Uint8Array)[] = [];

  const send = (data: string | Uint8Array) => {
    if (typeof data === "string") {
      if (data.length <= TERM_MAX_MESSAGE_BYTES) socket.send(data);
      return;
    }
    for (const chunk of chunkBytes(data)) socket.send(chunk);
  };

  socket.addEventListener("open", () => {
    const { sessionId, cols, rows } = request;
    socket.send(JSON.stringify({ token, sessionId, cols, rows }));
    for (const data of held.splice(0)) send(data);
  });
  socket.addEventListener("message", (message: { data: unknown }) => {
    if (done) return;
    if (typeof message.data === "string") port.postMessage(message.data);
    else if (message.data instanceof ArrayBuffer) port.postMessage(new Uint8Array(message.data));
  });
  socket.addEventListener("close", (close: CloseEvent) => {
    finish(close.code, close.reason);
  });
  socket.addEventListener("error", () => {
    if (socket.readyState !== WebSocket.CLOSED && socket.readyState !== WebSocket.CLOSING) socket.close();
  });

  port.on("message", ({ data }: { data: unknown }) => {
    const input = typeof data === "string" ? data : data instanceof Uint8Array ? data : undefined;
    if (input === undefined || done) return;
    if (socket.readyState === WebSocket.OPEN) send(input);
    else if (socket.readyState === WebSocket.CONNECTING) held.push(input);
  });
  port.on("close", () => {
    done = true;
    if (socket.readyState === WebSocket.OPEN || socket.readyState === WebSocket.CONNECTING)
      socket.close(TermCloseCode.normal);
  });
  port.start();
}
