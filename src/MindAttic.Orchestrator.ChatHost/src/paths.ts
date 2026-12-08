import os from "node:os";
import path from "node:path";

/** %LOCALAPPDATA%\MindAttic\Orchestrator, where ChatHost keeps its lock, discovery file and logs. */
export function dataDir(env: NodeJS.ProcessEnv = process.env): string {
  const local = env["LOCALAPPDATA"] || path.join(os.homedir(), "AppData", "Local");
  return path.join(local, "MindAttic", "Orchestrator");
}

export const lockFile = (dir: string): string => path.join(dir, "chathost.lock");
export const logDir = (dir: string): string => path.join(dir, "logs");
