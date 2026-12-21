import { mkdirSync, renameSync, writeFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";

/**
 * The open chats, kept in a file a repo's service reads to know a ChatHost chat still uses its repo while parked (M.ORCH-T5513,
 * PRS-T1714): Prose's Hub stops itself when no Prose client runs.
 */

/** One open chat, as the open-chats file lists it. */
export interface OpenChat {
  readonly chatId: string;
  readonly cwd: string;
  readonly provider: string | null;
  readonly login: string;
}

/** The open-chats file's shape: ChatHost's pid, so a reader can tell a file left by a ChatHost that died, and the chats. */
export interface OpenChatsFile {
  readonly pid: number;
  readonly at: string;
  readonly chats: readonly OpenChat[];
}

/** Where ChatHost keeps the open chats: %LOCALAPPDATA%\MindAttic\Orchestrator\open-chats.json. */
export function openChatsPath(env = process.env): string {
  const local = env.LOCALAPPDATA?.trim() ? env.LOCALAPPDATA.trim() : path.join(os.homedir(), "AppData", "Local");
  return path.join(local, "MindAttic", "Orchestrator", "open-chats.json");
}

/** Writes the open chats (via a temp file and a rename, so a reader never sees half of it); a failure is only logged by the caller. */
export function writeOpenChats(chats: readonly OpenChat[], file = openChatsPath()): void {
  mkdirSync(path.dirname(file), { recursive: true });
  const body: OpenChatsFile = { pid: process.pid, at: new Date().toISOString(), chats };
  const temp = `${file}.${String(process.pid)}.tmp`;
  writeFileSync(temp, JSON.stringify(body, null, 2), "utf8");
  renameSync(temp, file);
}
