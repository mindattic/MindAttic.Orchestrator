import { readFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";

/** ChatHost's data folder, as its paths.ts dataDir builds it. */
export function chatHostDir(): string {
  const local = process.env.LOCALAPPDATA || path.join(os.homedir(), "AppData", "Local");
  if (process.platform === "win32") return path.join(local, "MindAttic", "Orchestrator");
  if (process.platform === "darwin") return path.join(os.homedir(), "Library", "Application Support", "MindAttic", "Orchestrator");
  const xdg = process.env.XDG_DATA_HOME;
  return path.join(xdg?.startsWith("/") ? xdg : path.join(os.homedir(), ".local", "share"), "mindattic", "orchestrator");
}

interface Discovery {
  readonly pid: number;
  readonly port: number;
  readonly path: string;
}

/** A plain one-line failure: main prints its message and exits. */
export class ClientError extends Error {}

function isAlive(pid: number): boolean {
  try {
    process.kill(pid, 0);
    return true;
  } catch (e) {
    return (e as NodeJS.ErrnoException).code === "EPERM";
  }
}

function readTarget(): Discovery & { readonly token: string } {
  const dir = chatHostDir();
  let discovery: Discovery;
  let token: string;
  try {
    discovery = JSON.parse(readFileSync(path.join(dir, "chathost.json"), "utf8")) as Discovery;
    token = readFileSync(path.join(dir, "chathost.token"), "utf8").trim();
  } catch {
    throw new ClientError(`ChatHost is not running (no chathost.json and chathost.token in ${dir}).`);
  }
  if (!isAlive(discovery.pid)) throw new ClientError(`ChatHost is not running (process ${String(discovery.pid)} is gone).`);
  return { ...discovery, token };
}

type Pending = { resolve: (value: unknown) => void; reject: (error: Error) => void };

/** One socket to ChatHost: `session.hello` with the per-launch token, then `chat.*` calls and `chat.event` notifications. */
export class ChatHostClient {
  #socket!: WebSocket;
  #nextId = 1;
  readonly #pending = new Map<number, Pending>();
  onEvent: (event: Record<string, unknown>) => void = () => undefined;
  onClose: (reason: string) => void = () => undefined;

  async connect(): Promise<void> {
    const target = readTarget();
    const socket = new WebSocket(`ws://127.0.0.1:${String(target.port)}${target.path}`);
    this.#socket = socket;
    await new Promise<void>((resolve, reject) => {
      socket.addEventListener("open", () => resolve(), { once: true });
      socket.addEventListener("error", () => reject(new ClientError(`ChatHost refused the connection on port ${String(target.port)}.`)), { once: true });
    });
    socket.addEventListener("message", (message) => this.#receive(String(message.data)));
    socket.addEventListener("close", (close) => {
      const reason = close.reason || `code ${String(close.code)}`;
      for (const pending of this.#pending.values()) pending.reject(new ClientError(`ChatHost closed the connection (${reason}).`));
      this.#pending.clear();
      this.onClose(reason);
    });
    await this.call("session.hello", {
      token: target.token,
      protocolVersion: 1,
      client: "clilite",
      clientVersion: "1.0.0",
      capabilities: ["cancel", "events", "shutdown"],
    });
  }

  call<T>(method: string, params: unknown = {}): Promise<T> {
    const id = this.#nextId++;
    return new Promise<T>((resolve, reject) => {
      this.#pending.set(id, { resolve: resolve as (value: unknown) => void, reject });
      this.#socket.send(JSON.stringify({ jsonrpc: "2.0", id, method, params }));
    });
  }

  close(): void {
    this.onClose = () => undefined;
    this.#socket.close(1000, "detached");
  }

  #receive(text: string): void {
    let message: { id?: number; method?: string; params?: unknown; result?: unknown; error?: { message?: string } };
    try {
      message = JSON.parse(text) as typeof message;
    } catch {
      return;
    }
    if (message.id !== undefined) {
      const pending = this.#pending.get(message.id);
      if (!pending) return;
      this.#pending.delete(message.id);
      if (message.error) pending.reject(new ClientError(message.error.message ?? "ChatHost refused the call."));
      else pending.resolve(message.result);
    } else if (message.method === "event.chat.event" && message.params) {
      this.onEvent(message.params as Record<string, unknown>);
    }
  }
}
