import { createNodeHost, listenNodeHost, type NodeHostListener } from "@mindattic/electron-bridge/node";
import { acquire } from "./instance.js";
import { createLogger } from "./log.js";
import { dataDir, discoveryFileName, lockFile } from "./paths.js";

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
