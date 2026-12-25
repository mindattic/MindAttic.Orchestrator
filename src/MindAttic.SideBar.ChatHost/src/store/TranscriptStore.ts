import fs from "node:fs";
import path from "node:path";
import type { Logger } from "../log.js";
import type { ChatEvent, ChatHistory, ChatTranscriptEvent } from "../protocol/chat-events.js";
import { redactValue } from "../redact.js";

interface OpenBlock {
  readonly kind: "text.block" | "thinking.block";
  readonly parentToolUseId: string | null;
  readonly parts: string[];
  /** The seq of its last delta, where a block that never ends is written. */
  lastSeq: number;
}

interface Transcript {
  readonly blocks: Map<string, OpenBlock>;
  /** Lines appended and not yet written. */
  lines: string[];
  writing: Promise<void>;
  /** Whether this process has checked the file's last line for a tear. */
  checked: boolean;
  /** The last seq appended. */
  lastSeq: number;
  /** The seq written as the chat's mark: no event above it has been appended. */
  reserved: number;
}

/** Lines held before they are written even without a `turn.end`. */
const maxPendingLines = 256;

/** Seqs marked as taken at a time, so the mark is written once in this many events. */
const seqReserve = 1000;

/**
 * Each chat's events as a JSONL file, `{chatId}.jsonl`. A block's deltas are held until its `block.end` and written as
 * one `text.block` or `thinking.block` record at the `block.end`'s seq; `tool.input.delta`s are left out, as the
 * `tool.use` after them holds the whole input, and that input is written redacted. Lines are queued and written on
 * `turn.end`, on close and when many are waiting (a block still open at `turn.end` or close is written as it stands, at its last delta's seq), one write at a time per chat. A torn last line (ChatHost stopped
 * mid-write) is skipped when read and closed off before the next write.
 *
 * The queued lines and open blocks are lost if ChatHost crashes, while clients have already seen their seqs. So
 * `{chatId}.seq` holds a mark no published seq is above, written before {@link append} returns; close sets it to the
 * last seq.
 */
export class TranscriptStore {
  readonly #dir: string;
  readonly #log: Logger;
  readonly #chats = new Map<string, Transcript>();

  constructor(dir: string, log: Logger) {
    this.#dir = dir;
    this.#log = log;
  }

  file(chatId: string): string {
    return path.join(this.#dir, `${chatId}.jsonl`);
  }

  append(event: ChatEvent): void {
    const chat = this.#transcript(event.chatId);
    chat.lastSeq = event.seq;
    if (event.seq > chat.reserved) {
      chat.reserved = event.seq + seqReserve - 1;
      this.#mark(event.chatId, chat.reserved);
    }
    if (event.kind === "turn.end") this.#endBlocks(chat, event.chatId);
    const record = this.#record(chat, event);
    if (record !== null) chat.lines.push(`${JSON.stringify(record)}\n`);
    if (event.kind === "turn.end" || chat.lines.length >= maxPendingLines) void this.flush(event.chatId);
  }

  /** Writes what is queued for the chat; resolves once it and every earlier write are on disk. */
  flush(chatId: string): Promise<void> {
    const chat = this.#chats.get(chatId);
    if (chat === undefined) return Promise.resolve();
    if (chat.lines.length > 0) {
      const lines = chat.lines;
      chat.lines = [];
      chat.writing = chat.writing.then(() => this.#write(chatId, chat, lines.join("")));
    }
    return chat.writing;
  }

  /** Writes the chat's blocks that never ended as they stand, then everything queued, and forgets the chat. */
  async close(chatId: string): Promise<void> {
    const chat = this.#chats.get(chatId);
    if (chat === undefined) return;
    this.#endBlocks(chat, chatId);
    await this.flush(chatId);
    if (this.#chats.get(chatId) !== chat) return;
    this.#mark(chatId, chat.lastSeq);
    this.#chats.delete(chatId);
  }

  /** The chat's mark: no seq above it has been published; 0 without one. */
  markedSeq(chatId: string): number {
    try {
      return Number.parseInt(fs.readFileSync(this.#markFile(chatId), "utf8"), 10) || 0;
    } catch (err) {
      if ((err as NodeJS.ErrnoException).code !== "ENOENT") this.#log.warn("A chat's seq mark could not be read", { chatId, error: err });
      return 0;
    }
  }

  /** The chat's transcript as written, in seq order; undefined when it has none. */
  async read(chatId: string): Promise<ChatTranscriptEvent[] | undefined> {
    await this.flush(chatId);
    let text: string;
    try {
      text = await fs.promises.readFile(this.file(chatId), "utf8");
    } catch (err) {
      if ((err as NodeJS.ErrnoException).code === "ENOENT") return undefined;
      throw err;
    }
    const events: ChatTranscriptEvent[] = [];
    for (const line of text.split("\n")) {
      if (line.trim() === "") continue;
      try {
        events.push(JSON.parse(line) as ChatTranscriptEvent);
      } catch {
        // A torn line: ChatHost stopped while writing it.
      }
    }
    return events.sort((a, b) => a.seq - b.seq);
  }

  /** The chat's newest `limit` records below `beforeSeq` (all when not given), oldest first; undefined without a transcript. */
  async history(chatId: string, beforeSeq: number | undefined, limit: number): Promise<ChatHistory | undefined> {
    const events = await this.read(chatId);
    if (events === undefined) return undefined;
    const before = beforeSeq === undefined ? events : events.filter((event) => event.seq < beforeSeq);
    const start = Math.max(0, before.length - limit);
    return { events: before.slice(start), hasMore: start > 0 };
  }

  #transcript(chatId: string): Transcript {
    let chat = this.#chats.get(chatId);
    if (chat === undefined) {
      chat = { blocks: new Map(), lines: [], writing: Promise.resolve(), checked: false, lastSeq: 0, reserved: 0 };
      this.#chats.set(chatId, chat);
    }
    return chat;
  }

  #record(chat: Transcript, event: ChatEvent): ChatTranscriptEvent | null {
    switch (event.kind) {
      case "text.delta":
      case "thinking.delta": {
        let block = chat.blocks.get(event.blockId);
        if (block === undefined) {
          block = {
            kind: event.kind === "text.delta" ? "text.block" : "thinking.block",
            parentToolUseId: event.parentToolUseId,
            parts: [],
            lastSeq: event.seq,
          };
          chat.blocks.set(event.blockId, block);
        }
        block.parts.push(event.text);
        block.lastSeq = event.seq;
        return null;
      }
      case "block.end": {
        const block = chat.blocks.get(event.blockId);
        if (block === undefined) return event;
        chat.blocks.delete(event.blockId);
        return { chatId: event.chatId, seq: event.seq, at: event.at, ...this.#blockBody(event.blockId, block) };
      }
      case "tool.input.delta":
        return null;
      case "tool.use":
      case "permission.request":
        return { ...event, input: redactValue(event.input) };
      default:
        return event;
    }
  }

  /** Queues the chat's open blocks as they stand, each at its last delta's seq: a turn or the chat ended before they did. */
  #endBlocks(chat: Transcript, chatId: string): void {
    const at = new Date().toISOString();
    for (const [blockId, block] of chat.blocks) {
      chat.lines.push(`${JSON.stringify({ chatId, seq: block.lastSeq, at, ...this.#blockBody(blockId, block) })}\n`);
    }
    chat.blocks.clear();
  }

  #blockBody(blockId: string, block: OpenBlock): { kind: OpenBlock["kind"]; blockId: string; text: string; parentToolUseId: string | null } {
    return { kind: block.kind, blockId, text: block.parts.join(""), parentToolUseId: block.parentToolUseId };
  }

  async #write(chatId: string, chat: Transcript, text: string): Promise<void> {
    const file = this.file(chatId);
    try {
      if (!chat.checked) {
        await fs.promises.mkdir(this.#dir, { recursive: true });
        if (await this.#torn(file)) text = `\n${text}`;
        chat.checked = true;
      }
      await fs.promises.appendFile(file, text, "utf8");
    } catch (err) {
      this.#log.warn("A chat's transcript could not be written", { chatId, error: err });
    }
  }

  #markFile(chatId: string): string {
    return path.join(this.#dir, `${chatId}.seq`);
  }

  /** Synchronous, so the mark is with the OS before the event it covers reaches a client. */
  #mark(chatId: string, seq: number): void {
    try {
      fs.mkdirSync(this.#dir, { recursive: true });
      fs.writeFileSync(this.#markFile(chatId), String(seq), "utf8");
    } catch (err) {
      this.#log.warn("A chat's seq mark could not be written", { chatId, error: err });
    }
  }

  /** Whether the file's last line has no newline after it. */
  async #torn(file: string): Promise<boolean> {
    let handle: fs.promises.FileHandle;
    try {
      handle = await fs.promises.open(file, "r");
    } catch {
      return false;
    }
    try {
      const { size } = await handle.stat();
      if (size === 0) return false;
      const last = Buffer.alloc(1);
      await handle.read(last, 0, 1, size - 1);
      return last[0] !== 0x0a;
    } finally {
      await handle.close();
    }
  }
}
