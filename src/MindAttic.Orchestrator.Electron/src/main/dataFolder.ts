import { homedir } from "node:os";
import path from "node:path";

/** Where the folder is built from (a seam for tests): the OS, the environment and the home folder. */
export interface PathEnvironment {
  readonly platform: string;
  readonly env: Readonly<Record<string, string | undefined>>;
  readonly home: string;
}

const current = (): PathEnvironment => ({ platform: process.platform, env: process.env, home: homedir() });

/**
 * The Orchestrator's per-user data folder, as ChatHost's src/paths.ts and the .NET hosts' IPlatformPaths.DataFolder make
 * it (M.ORCH-T4001): %LOCALAPPDATA%\MindAttic\Orchestrator, ~/Library/Application Support/MindAttic/Orchestrator, or
 * $XDG_DATA_HOME/mindattic/orchestrator when that is absolute, else ~/.local/share/mindattic/orchestrator.
 */
export function dataFolder(on: PathEnvironment = current()): string {
  if (on.platform === "win32") {
    // eslint-disable-next-line @typescript-eslint/prefer-nullish-coalescing -- an empty LOCALAPPDATA falls back too
    const local = on.env.LOCALAPPDATA || path.win32.join(on.home, "AppData", "Local");
    return path.win32.join(local, "MindAttic", "Orchestrator");
  }
  if (on.platform === "darwin")
    return path.posix.join(on.home, "Library", "Application Support", "MindAttic", "Orchestrator");
  const xdg = on.env.XDG_DATA_HOME;
  const share = xdg?.startsWith("/") ? xdg : path.posix.join(on.home, ".local", "share");
  return path.posix.join(share, "mindattic", "orchestrator");
}
