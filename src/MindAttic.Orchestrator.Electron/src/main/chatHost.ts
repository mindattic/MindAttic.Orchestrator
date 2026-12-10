import { spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { readFile } from "node:fs/promises";
import { dirname, join, resolve } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import {
  isVersionInRange,
  PROTOCOL_VERSION,
  type Transport,
  type TransportFactory,
  webSocketTransport,
} from "@mindattic/electron-bridge";
import { withHelloToken } from "@mindattic/electron-bridge/main";
import { hashesEqual, isDiscoveryFile, isProcessAlive, tokenHash } from "@mindattic/electron-main";
import { app } from "electron";
import {
  CHATHOST_DISCOVERY_FILE,
  CHATHOST_EXE_ENV,
  CHATHOST_TOKEN_FILE,
  chatHostLaunches,
  type ChatHostTarget,
  type DiscoveryChecks,
  liveChatHost,
  pickChatHostLaunch,
} from "../shared/chatHost";

const START_TIMEOUT_MS = 60_000;
const POLL_MS = 250;

const checks: DiscoveryChecks = {
  isDiscoveryFile,
  isProcessAlive,
  isProtocolInRange: (min, max) => isVersionInRange(PROTOCOL_VERSION, min, max),
  tokenHash,
  hashesEqual,
};

async function readText(file: string): Promise<string | undefined> {
  try {
    return await readFile(file, "utf8");
  } catch {
    return undefined;
  }
}

async function findChatHost(folder: string): Promise<ChatHostTarget | undefined> {
  const discovery = await readText(join(folder, CHATHOST_DISCOVERY_FILE));
  return liveChatHost(discovery, await readText(join(folder, CHATHOST_TOKEN_FILE)), checks);
}

/** Starts ChatHost detached so it outlives this app; ChatHost makes its own token, and its lock makes a second start exit. */
function startChatHost(): void {
  const launches = chatHostLaunches({
    exeEnv: process.env[CHATHOST_EXE_ENV],
    appFolder: dirname(process.execPath),
    appPath: app.getAppPath(),
    isPackaged: app.isPackaged,
    resolve,
    platform: process.platform,
    resourcesPath: process.resourcesPath,
  });
  const launch = pickChatHostLaunch(launches, existsSync);
  if (!launch) throw new Error(`ChatHost was not found. Searched: ${launches.map((l) => l.file).join("; ")}`);
  spawn(launch.command, [...launch.args], {
    cwd: dirname(launch.file),
    detached: true,
    stdio: "ignore",
    windowsHide: true,
  }).unref();
}

async function waitForChatHost(folder: string): Promise<ChatHostTarget> {
  const deadline = Date.now() + START_TIMEOUT_MS;
  for (;;) {
    const target = await findChatHost(folder);
    if (target) return target;
    if (Date.now() >= deadline)
      throw new Error(
        `ChatHost did not write a live ${CHATHOST_DISCOVERY_FILE} within ${String(START_TIMEOUT_MS / 1000)} s.`,
      );
    await delay(POLL_MS);
  }
}

/**
 * The `backends.chat` endpoint (M.ORCH-T4680): per connect, a live ChatHost from chathost.json and chathost.token in
 * `folder`, else one started and waited for; its socket's `session.hello` gets the token here, so it never leaves Main.
 * ChatHost isn't stopped on quit: endpoint backends aren't supervised.
 */
export function chatHostEndpoint(folder: string): TransportFactory {
  let starting: Promise<ChatHostTarget> | undefined;
  const target = async (): Promise<ChatHostTarget> => {
    const live = await findChatHost(folder);
    if (live) return live;
    starting ??= (async () => {
      startChatHost();
      return waitForChatHost(folder);
    })().finally(() => {
      starting = undefined;
    });
    return starting;
  };
  return async (): Promise<Transport> => {
    const { port, path, token } = await target();
    const inner = await webSocketTransport(`ws://127.0.0.1:${String(port)}${path}`)();
    return {
      send: (text) => {
        inner.send(withHelloToken(text, token));
      },
      onMessage: (listener) => inner.onMessage(listener),
      onClose: (listener) => inner.onClose(listener),
      close: (code, reason) => {
        inner.close(code, reason);
      },
    };
  };
}
