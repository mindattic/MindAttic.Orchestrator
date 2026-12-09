import os from "node:os";
import path from "node:path";

/** %LOCALAPPDATA%\MindAttic\Orchestrator, where ChatHost keeps its lock and discovery file. */
export function dataDir(env: NodeJS.ProcessEnv = process.env): string {
  // eslint-disable-next-line @typescript-eslint/prefer-nullish-coalescing -- an empty LOCALAPPDATA falls back too
  const local = env.LOCALAPPDATA || path.join(os.homedir(), "AppData", "Local");
  return path.join(local, "MindAttic", "Orchestrator");
}

/** %LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\prompt-images, Core's PromptImages.CacheDirectory. */
export function promptImagesDir(env: NodeJS.ProcessEnv = process.env): string {
  return path.join(path.dirname(dataDir(env)), "MindAttic.Orchestrator", "prompt-images");
}

/** Where the chats' transcripts (`{chatId}.jsonl`) and their index (`chats.json`) are kept. */
export const chatsDir = (dir: string): string => path.join(dir, "chats");

export const lockFile = (dir: string): string => path.join(dir, "chathost.lock");
/** The discovery file in `dir`; `chathost.token` beside it holds the per-launch token. */
export const discoveryFileName = "chathost.json";
