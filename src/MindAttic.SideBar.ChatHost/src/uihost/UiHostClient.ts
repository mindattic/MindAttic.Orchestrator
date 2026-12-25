import fs from "node:fs/promises";
import path from "node:path";
import { BridgeClient, BridgeError, webSocketTransport } from "@mindattic/electron-bridge";
import type { ChatLaunch, FlowReport, FlowReported } from "../protocol/chat-rpc.js";

const discoveryFileName = "uihost.json";
const tokenFileName = "uihost.token";

async function read(file: string): Promise<string> {
  try {
    return await fs.readFile(file, "utf8");
  } catch (err) {
    throw new BridgeError("hostUnavailable", `UiHost isn't running: ${path.basename(file)} can't be read.`, { cause: err });
  }
}

/**
 * ChatHost's connection to this machine's UiHost, as role `chathost` (docs/electron/protocol.md section 2): the
 * discovery file's port and path, the token file beside it. It connects on the first call and again after a close.
 * The token and a `chat.launchEnv` result are never logged.
 */
export class UiHostClient {
  readonly #dir: string;
  #connecting: Promise<BridgeClient> | undefined;

  /** `dir` is the folder holding uihost.json, %LOCALAPPDATA%\MindAttic\MindAttic.SideBar. */
  constructor(dir: string) {
    this.#dir = dir;
  }

  /** claude.exe and its environment for `login` ("" is the global login) in `cwd`, billed to the login, with `provider`'s API key. */
  async launchEnv(login: string, cwd: string, provider?: string | null): Promise<ChatLaunch> {
    const client = await this.#client();
    return client.call<ChatLaunch>("chat.launchEnv", { cwd, ...(login === "" ? {} : { login }), ...(provider ? { provider } : {}) });
  }

  /** Hands UiHost ChatHost's flow counts; answers when to report again. */
  async reportFlow(report: FlowReport): Promise<FlowReported> {
    const client = await this.#client();
    return client.call<FlowReported>("flow.report", report);
  }

  close(): void {
    const connecting = this.#connecting;
    this.#connecting = undefined;
    void connecting?.then(
      (client) => {
        client.close();
      },
      () => undefined,
    );
  }

  #client(): Promise<BridgeClient> {
    if (this.#connecting !== undefined) return this.#connecting;
    const connecting = this.#connect();
    this.#connecting = connecting;
    const forget = (): void => {
      if (this.#connecting === connecting) this.#connecting = undefined;
    };
    connecting.then((client) => client.onClose(forget), forget);
    return connecting;
  }

  async #connect(): Promise<BridgeClient> {
    const discovery: unknown = JSON.parse(await read(path.join(this.#dir, discoveryFileName)));
    const token = (await read(path.join(this.#dir, tokenFileName))).trim();
    const { port, path: socketPath } = (discovery ?? {}) as { port?: unknown; path?: unknown };
    if (typeof port !== "number" || !Number.isInteger(port) || port <= 0) {
      throw new BridgeError("hostUnavailable", `UiHost isn't running: ${discoveryFileName} names no port.`);
    }
    const client = new BridgeClient({
      transport: webSocketTransport(`ws://127.0.0.1:${port.toString()}${typeof socketPath === "string" ? socketPath : "/bridge"}`),
      token,
      client: "MindAttic.Orchestrator.ChatHost",
      role: "chathost",
      capabilities: [],
    });
    await client.connect();
    return client;
  }
}
