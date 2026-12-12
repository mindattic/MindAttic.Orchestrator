import fs from "node:fs";
import path from "node:path";
import type { Logger } from "../log.js";

/** One chat in `chats.json`; times are ISO 8601 UTC. */
export interface ChatIndexEntry {
  readonly chatId: string;
  readonly login: string;
  readonly cwd: string;
  readonly title: string;
  readonly sdkSessionId: string | null;
  readonly model: string | null;
  readonly permissionMode: string | null;
  /** The claim's agent id it runs as (M.ORCH-T4861); absent or null for a chat no ticket started. */
  readonly agentId?: string | null;
  readonly createdAt: string;
  readonly updatedAt: string;
  readonly closedAt: string | null;
}

export type ChatIndexChange = Partial<Omit<ChatIndexEntry, "chatId" | "createdAt">>;

/**
 * Every chat ChatHost has made, open or closed, kept in `chats.json`. Read once when made; each change is written whole
 * to a temporary file that replaces it, one write at a time. A file that cannot be read starts an empty index.
 */
export class ChatIndex {
  readonly #file: string;
  readonly #log: Logger;
  readonly #entries = new Map<string, ChatIndexEntry>();
  #writing: Promise<void> = Promise.resolve();
  #dirty = false;

  constructor(file: string, log: Logger) {
    this.#file = file;
    this.#log = log;
    let text: string;
    try {
      text = fs.readFileSync(file, "utf8");
    } catch {
      return;
    }
    try {
      const parsed: unknown = JSON.parse(text);
      if (!Array.isArray(parsed)) throw new Error("chats.json is not a list.");
      for (const entry of parsed as ChatIndexEntry[]) {
        if (typeof entry.chatId === "string" && entry.chatId !== "") this.#entries.set(entry.chatId, entry);
      }
    } catch (err) {
      log.warn("The chats index could not be read; it starts empty", { file, error: err });
    }
  }

  get(chatId: string): ChatIndexEntry | undefined {
    return this.#entries.get(chatId);
  }

  list(): ChatIndexEntry[] {
    return [...this.#entries.values()];
  }

  add(entry: Omit<ChatIndexEntry, "createdAt" | "updatedAt" | "closedAt">): void {
    const now = new Date().toISOString();
    this.#entries.set(entry.chatId, { ...entry, createdAt: now, updatedAt: now, closedAt: null });
    this.#save();
  }

  /** Changes a chat's entry and stamps `updatedAt`; a chat the index does not hold is ignored. */
  update(chatId: string, change: ChatIndexChange): void {
    const entry = this.#entries.get(chatId);
    if (entry === undefined) return;
    this.#entries.set(chatId, { ...entry, updatedAt: new Date().toISOString(), ...change });
    this.#save();
  }

  /** Resolves once every change made so far is on disk. */
  flush(): Promise<void> {
    return this.#writing;
  }

  #save(): void {
    if (this.#dirty) return;
    this.#dirty = true;
    this.#writing = this.#writing.then(async () => {
      this.#dirty = false;
      const temp = `${this.#file}.tmp`;
      try {
        await fs.promises.mkdir(path.dirname(this.#file), { recursive: true });
        await fs.promises.writeFile(temp, JSON.stringify(this.list(), null, 2), "utf8");
        await fs.promises.rename(temp, this.#file);
      } catch (err) {
        this.#log.warn("The chats index could not be written", { file: this.#file, error: err });
      }
    });
  }
}
