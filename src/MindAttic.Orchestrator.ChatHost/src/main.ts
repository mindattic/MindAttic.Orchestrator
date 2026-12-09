import { acquire } from "./instance.js";
import { createLogger } from "./log.js";
import { dataDir, lockFile, logDir } from "./paths.js";

const dir = dataDir();
const log = createLogger(logDir(dir));

const taken = acquire(lockFile(dir));
if ("heldBy" in taken) {
  log.info("ChatHost is already running; this start exits", { heldBy: taken.heldBy });
  process.exit(0);
}
const lock = taken;

log.info("ChatHost started", { pid: process.pid, node: process.version });

let stopping = false;
function stop(reason: string, code = 0): void {
  if (stopping) return;
  stopping = true;
  log.info("ChatHost stopping", { reason });
  lock.release();
  process.exit(code);
}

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

// Keeps the process alive until the Bridge server (from @mindattic/electron-bridge) listens in its place.
setInterval(() => undefined, 1 << 30);
