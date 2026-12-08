import fs from "node:fs";
import path from "node:path";

/** The machine's one ChatHost: a lock file holding the owner's pid, taken only while no live process holds it. */
export interface InstanceLock {
  readonly path: string;
  readonly pid: number;
  release(): void;
}

export function isAlive(pid: number): boolean {
  if (!Number.isInteger(pid) || pid <= 0) return false;
  try {
    process.kill(pid, 0);
    return true;
  } catch (err) {
    return (err as NodeJS.ErrnoException).code === "EPERM";
  }
}

function readPid(file: string): number | undefined {
  try {
    const pid = Number.parseInt(fs.readFileSync(file, "utf8").trim(), 10);
    return Number.isNaN(pid) ? undefined : pid;
  } catch {
    return undefined;
  }
}

/**
 * Takes the lock at `file` for `pid`, or returns the live holder's pid when another ChatHost owns it. A lock left by a
 * process that is gone is replaced.
 */
export function acquire(file: string, pid: number = process.pid): InstanceLock | { heldBy: number } {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  for (let attempt = 0; attempt < 3; attempt++) {
    try {
      const fd = fs.openSync(file, "wx");
      try {
        fs.writeSync(fd, String(pid));
      } finally {
        fs.closeSync(fd);
      }
      return {
        path: file,
        pid,
        release() {
          if (readPid(file) === pid) fs.rmSync(file, { force: true });
        },
      };
    } catch (err) {
      if ((err as NodeJS.ErrnoException).code !== "EEXIST") throw err;
    }
    const holder = readPid(file);
    if (holder !== undefined && isAlive(holder)) return { heldBy: holder };
    fs.rmSync(file, { force: true });
  }
  return { heldBy: readPid(file) ?? 0 };
}
