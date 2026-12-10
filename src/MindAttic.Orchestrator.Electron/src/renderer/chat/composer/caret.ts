import type { ChatCommand } from "../../../shared/chat-contract";

/**
 * What the text before the caret is completing (M.ORCH-T3675): a `mention` is an `@` at the start of a word, its query
 * the rest of the word up to the caret; a `slash` is a `/` at the very start of the draft, its query the command name
 * typed so far. `start` is where the trigger character sits and `end` where its word ends.
 */
export interface CompletionTrigger {
  readonly kind: "mention" | "slash";
  readonly start: number;
  readonly end: number;
  readonly query: string;
}

/** How long typing must pause before an @ mention searches the chat's folder. */
export const mentionSearchDelayMs = 80;

/** The most files one search asks ChatHost for. */
export const mentionSearchLimit = 20;

/** The trigger the caret is in, or null: a leading slash command first, else an @ mention. */
export function completionTrigger(text: string, caret: number): CompletionTrigger | null {
  if (caret < 1 || caret > text.length) return null;
  const end = wordEnd(text, caret);
  if (text.startsWith("/")) {
    const query = text.slice(1, caret);
    if (!/\s/.test(query)) return { kind: "slash", start: 0, end, query };
  }
  let start = caret;
  while (start > 0 && !/\s/.test(text.charAt(start - 1))) start--;
  if (text.charAt(start) !== "@") return null;
  return { kind: "mention", start, end, query: text.slice(start + 1, caret) };
}

function wordEnd(text: string, caret: number): number {
  let end = caret;
  while (end < text.length && !/\s/.test(text.charAt(end))) end++;
  return end;
}

/** The commands matching `query`: names starting with it first, then names containing it, then descriptions; case is ignored. */
export function filterCommands(commands: readonly ChatCommand[], query: string): ChatCommand[] {
  const q = query.toLowerCase();
  const rank = (c: ChatCommand): number => {
    const name = c.name.toLowerCase();
    if (name.startsWith(q)) return 0;
    if (name.includes(q)) return 1;
    if (c.description.toLowerCase().includes(q)) return 2;
    return -1;
  };
  return commands
    .map((command, index) => ({ command, index, rank: rank(command) }))
    .filter((r) => r.rank >= 0)
    .sort((a, b) => a.rank - b.rank || a.index - b.index)
    .map((r) => r.command);
}

/** A file path as an @ mention; one with whitespace is quoted so it stays one word. */
export function mentionText(path: string): string {
  return /\s/.test(path) ? `@"${path}"` : `@${path}`;
}

/** A command as typed: its slash and name. */
export function commandText(name: string): string {
  return `/${name.replace(/^\//, "")}`;
}

/** The draft with the trigger's word replaced by `value` and a space, and where the caret goes after it. */
export function insertCompletion(
  text: string,
  trigger: CompletionTrigger,
  value: string,
): { readonly text: string; readonly caret: number } {
  const rest = text.slice(trigger.end);
  const inserted = rest.startsWith(" ") ? value : `${value} `;
  const before = text.slice(0, trigger.start) + inserted;
  return { text: before + rest, caret: before.length + (rest.startsWith(" ") ? 1 : 0) };
}

/** The highlighted row after moving `delta` rows through `count`, wrapping at either end. */
export function moveActive(active: number, delta: number, count: number): number {
  if (count <= 0) return 0;
  return (((active + delta) % count) + count) % count;
}

/** Commands this page has its own picker for: choosing one opens the picker instead of sending it. */
const pickerCommands: Readonly<Record<string, "model" | "mode">> = { model: "model", permissions: "mode" };

/** The picker a command opens here, or null when it is sent to the SDK as typed. */
export function commandPicker(name: string): "model" | "mode" | null {
  return pickerCommands[name.replace(/^\//, "").toLowerCase()] ?? null;
}

/** Each popup trigger closed with Esc stays closed until the caret leaves it: this names one. */
export function triggerKey(trigger: CompletionTrigger | null): string | null {
  return trigger ? `${trigger.kind}:${String(trigger.start)}` : null;
}
