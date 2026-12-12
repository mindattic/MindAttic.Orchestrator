import { randomUUID } from "node:crypto";
import fs from "node:fs/promises";
import os from "node:os";
import path from "node:path";
import { defaultToolResultMaxChars, resultText, todos, toolCall } from "../events/normalize.js";
import type { ChatEventBody, ChatUsage } from "../protocol/chat-events.js";

/**
 * A resumed Claude session's earlier turns as chat events (M.ORCH-T4856), so a terminal CLI turned chat keeps its
 * conversation on the page. Read from the session's own JSONL transcript under the login's Claude config folder.
 */

/** The most transcript lines read: a long session shows its latest part. */
export const historyMaxLines = 4000;

const noUsage: ChatUsage = { input: 0, output: 0, cacheRead: 0, cacheCreation: 0 };

/** The login's Claude config folder: the launch's CLAUDE_CONFIG_DIR, else ~/.claude. */
export function configDirOf(env: Readonly<Record<string, string | null>>): string {
  return env.CLAUDE_CONFIG_DIR ?? path.join(os.homedir(), ".claude");
}

/** `<configDir>/projects/<any>/<sessionId>.jsonl`, or undefined when no project folder holds it. */
export async function findSessionFile(configDir: string, sessionId: string): Promise<string | undefined> {
  const projects = path.join(configDir, "projects");
  let dirs;
  try {
    dirs = await fs.readdir(projects, { withFileTypes: true });
  } catch {
    return undefined;
  }
  for (const dir of dirs) {
    if (!dir.isDirectory()) continue;
    const file = path.join(projects, dir.name, `${sessionId}.jsonl`);
    try {
      await fs.access(file);
      return file;
    } catch {
      // Not in this project.
    }
  }
  return undefined;
}

export interface HistoryEvent {
  readonly at: string;
  readonly body: ChatEventBody;
}

interface Line {
  readonly type?: unknown;
  readonly uuid?: unknown;
  readonly timestamp?: unknown;
  readonly isSidechain?: unknown;
  readonly isMeta?: unknown;
  readonly message?: { readonly content?: unknown };
}

/** What the person typed in a user line, or null for a line that is only tool results or Claude Code's own note. */
function typed(content: unknown): string | null {
  const parts: string[] = [];
  if (typeof content === "string") parts.push(content);
  else if (Array.isArray(content)) {
    for (const block of content as { type?: unknown; text?: unknown }[]) {
      if (block.type === "text" && typeof block.text === "string") parts.push(block.text);
      else if (block.type === "image") parts.push("[image]");
    }
  }
  const text = parts.join("\n").trim();
  if (text === "" || /^<(command-|local-command-|system-reminder|task-notification)/.test(text)) return null;
  return text;
}

/** The events `lines` (a session's JSONL, oldest first) replay as: one turn per typed message, its reply's text,
 * thinking and tool calls, and their results. Subagent and meta lines are left out. */
export function historyEvents(lines: readonly string[], toolResultMaxChars = defaultToolResultMaxChars): HistoryEvent[] {
  const out: HistoryEvent[] = [];
  const turn: { id: string | null } = { id: null };
  let at = new Date(0).toISOString();
  const end = (): void => {
    if (turn.id === null) return;
    out.push({ at, body: { kind: "turn.end", turnId: turn.id, usage: noUsage, costUsd: 0, durationMs: 0, stopReason: null } });
    turn.id = null;
  };
  const begin = (userMessageId: string | null, userText: string | null): void => {
    end();
    const turnId = randomUUID();
    turn.id = turnId;
    out.push({ at, body: { kind: "turn.start", turnId, userMessageId, userText } });
  };
  for (const raw of lines.slice(-historyMaxLines)) {
    let line: Line;
    try {
      line = JSON.parse(raw) as Line;
    } catch {
      continue;
    }
    if (line.isSidechain === true || line.isMeta === true) continue;
    if (typeof line.timestamp === "string") at = line.timestamp;
    const uuid = typeof line.uuid === "string" ? line.uuid : randomUUID();
    const content = line.message?.content;
    if (line.type === "user") {
      const text = typed(content);
      if (text !== null) {
        begin(uuid, text);
        continue;
      }
      if (!Array.isArray(content)) continue;
      for (const block of content as { type?: unknown; tool_use_id?: unknown; content?: unknown; is_error?: unknown }[]) {
        if (block.type !== "tool_result" || typeof block.tool_use_id !== "string") continue;
        const result = resultText(block.content);
        const truncated = result.length > toolResultMaxChars;
        out.push({
          at,
          body: {
            kind: "tool.result",
            toolUseId: block.tool_use_id,
            isError: block.is_error === true,
            content: truncated ? result.slice(0, toolResultMaxChars) : result,
            truncated,
            parentToolUseId: null,
          },
        });
      }
    } else if (line.type === "assistant" && Array.isArray(content)) {
      if (turn.id === null) begin(null, null);
      (content as { type?: unknown; text?: unknown; thinking?: unknown }[]).forEach((block, index) => {
        const blockId = `${uuid}:${String(index)}`;
        const call = toolCall(block);
        if (call !== null) {
          out.push({ at, body: { kind: "tool.use", toolUseId: call.id, name: call.name, input: call.input, parentToolUseId: null } });
          const items = call.name === "TodoWrite" ? todos(call.input) : null;
          if (items !== null) out.push({ at, body: { kind: "todo.update", items } });
        } else if (block.type === "text" && typeof block.text === "string" && block.text !== "") {
          out.push({ at, body: { kind: "text.delta", blockId, text: block.text, parentToolUseId: null } }, { at, body: { kind: "block.end", blockId } });
        } else if (block.type === "thinking" && typeof block.thinking === "string" && block.thinking !== "") {
          out.push({ at, body: { kind: "thinking.delta", blockId, text: block.thinking, parentToolUseId: null } }, { at, body: { kind: "block.end", blockId } });
        }
      });
    }
  }
  end();
  return out;
}

/** The session's earlier turns, or none when its transcript can't be found or read. */
export async function importHistory(env: Readonly<Record<string, string | null>>, sessionId: string): Promise<HistoryEvent[]> {
  const file = await findSessionFile(configDirOf(env), sessionId);
  if (file === undefined) return [];
  try {
    return historyEvents((await fs.readFile(file, "utf8")).split(/\r?\n/).filter((line) => line !== ""));
  } catch {
    return [];
  }
}
