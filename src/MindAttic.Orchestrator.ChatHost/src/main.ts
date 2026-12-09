import { query } from "@anthropic-ai/claude-agent-sdk";
import { BridgeError } from "@mindattic/electron-bridge";
import { createNodeHost, listenNodeHost, type NodeHostListener } from "@mindattic/electron-bridge/node";
import type { z } from "zod";
import { acquire } from "./instance.js";
import { createLogger } from "./log.js";
import { dataDir, discoveryFileName, lockFile, promptImagesDir } from "./paths.js";
import { chatEventName } from "./protocol/chat-events.js";
import { chatCloseParams, chatCreateParams, chatSearchFilesParams, chatSendParams, chatSubscribeParams, chatUnsubscribeParams } from "./protocol/chat-rpc.js";
import { SessionManager } from "./sessions/SessionManager.js";
import { UiHostClient } from "./uihost/UiHostClient.js";

const dir = dataDir();
const log = createLogger();

const taken = acquire(lockFile(dir));
if ("heldBy" in taken) {
  log.info("ChatHost is already running; this start exits", { heldBy: taken.heldBy });
  process.exit(0);
}
const lock = taken;

log.info("ChatHost started", { pid: process.pid, node: process.version });

let listener: NodeHostListener | undefined;
let stopping = false;
function stop(reason: string, code = 0): void {
  if (stopping) return;
  stopping = true;
  log.info("ChatHost stopping", { reason });
  chats.closeAll();
  uiHost.close();
  host.shutdown(reason);
  void (listener?.stop() ?? Promise.resolve()).finally(() => {
    lock.release();
    process.exit(code);
  });
}

const host = createNodeHost({
  name: "MindAttic.Orchestrator.ChatHost",
  onShutdown: (reason) => {
    stop(reason);
  },
});

const uiHost = new UiHostClient(dir);
const chats = new SessionManager({
  queryFn: query,
  launchEnv: (login, cwd) => uiHost.launchEnv(login, cwd),
  log,
  imagesDir: promptImagesDir(),
  emit: (event) => {
    host.emit(chatEventName, event);
  },
});

function parse<S extends z.ZodType>(schema: S, params: unknown): z.infer<S> {
  const parsed = schema.safeParse(params);
  if (!parsed.success) throw new BridgeError("invalidParams", parsed.error.issues.map((i) => `${i.path.join(".")}: ${i.message}`).join("; "));
  return parsed.data;
}

host.mapMethod("chat.create", (params) => chats.create(parse(chatCreateParams, params)));
host.mapMethod("chat.send", (params) => chats.send(parse(chatSendParams, params)));
host.mapMethod("chat.list", () => chats.list());
host.mapMethod("chat.subscribe", (params, { sessionId }) => chats.subscribe(parse(chatSubscribeParams, params), sessionId));
host.mapMethod("chat.unsubscribe", (params, { sessionId }) => {
  chats.unsubscribe(parse(chatUnsubscribeParams, params), sessionId);
  return {};
});
host.mapMethod("chat.searchFiles", (params) => chats.searchFiles(parse(chatSearchFilesParams, params)));
host.mapMethod("chat.close", (params) => {
  chats.close(parse(chatCloseParams, params));
  return {};
});

process.on("SIGINT", () => {
  stop("SIGINT");
});
process.on("SIGTERM", () => {
  stop("SIGTERM");
});
process.on("SIGBREAK", () => {
  stop("SIGBREAK");
});
process.on("uncaughtException", (err) => {
  log.error("Unhandled exception", { error: err });
  stop("uncaughtException", 1);
});
process.on("unhandledRejection", (reason) => {
  log.error("Unhandled rejection", { reason });
});

listenNodeHost(host, { folder: dir, fileName: discoveryFileName }).then(
  (listening) => {
    if (stopping) {
      void listening.stop();
      return;
    }
    listener = listening;
    log.info("ChatHost listening", { port: listening.port, path: listening.path, discoveryFile: listening.discoveryFile });
  },
  (err: unknown) => {
    log.error("ChatHost could not listen", { error: err });
    stop("listen failed", 1);
  },
);
