import type { TabsSlice } from "../notices/toastBridge";

/** Why a chosen chat CLI isn't sent to: the renderer has no ChatHost connection to send through yet. */
export const chatSendMissing = "Chat CLIs aren't sent to from here yet: that waits on chat.send (M.ORCH-T4069)";

/** A CLI the compose box can send to: a terminal or chat tab, named by its repo or title and its login. */
export interface ComposeTarget {
  readonly id: string;
  readonly label: string;
  readonly kind: "terminal" | "chat";
}

/** Every CLI tab of every login, in the tabs slice's order. */
export function composeTargets(tabs: TabsSlice | undefined): ComposeTarget[] {
  return (tabs?.logins ?? []).flatMap((login) =>
    login.tabs.map((tab) => ({ id: tab.id, label: `${tab.repo ?? tab.title} · ${login.login}`, kind: tab.kind })),
  );
}

/** "[Image #k]", as the draft's text names its k-th image. */
export const imagePlaceholder = (k: number): string => `[Image #${String(k)}]`;

/**
 * `text` with the placeholders for `count` new images, numbered from `first`, put over the selection from `start` to `end`
 * (WPF's Alt+V at the caret), and where the caret goes after them.
 */
export function insertPlaceholders(text: string, start: number, end: number, first: number, count: number): { text: string; caret: number } {
  const inserted = Array.from({ length: count }, (_, i) => imagePlaceholder(first + i)).join(" ");
  return { text: text.slice(0, start) + inserted + text.slice(end), caret: start + inserted.length };
}

/** The chosen CLIs by kind, in `all`'s order: the terminal ones cmd.prompts.queue queues on, and the chat ones. */
export function splitTargets(chosen: ReadonlySet<string>, all: readonly ComposeTarget[]): { terminals: string[]; chats: string[] } {
  const picked = all.filter((target) => chosen.has(target.id));
  return { terminals: picked.filter((t) => t.kind === "terminal").map((t) => t.id), chats: picked.filter((t) => t.kind === "chat").map((t) => t.id) };
}

/** A blob's bytes in base64, as cmd.prompts.queue takes a pasted image. */
export async function base64Of(blob: Blob): Promise<string> {
  const bytes = new Uint8Array(await blob.arrayBuffer());
  let binary = "";
  for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(binary);
}

/** What the box says after a send: how many CLIs it was queued on, or why on none, and the chat CLIs it left out. */
export function sendResultText(result: { readonly queued: readonly string[]; readonly problems: readonly string[] }, chats: number): string {
  const parts = result.problems.length > 0 ? [...result.problems] : [`Queued on ${String(result.queued.length)} CLI${result.queued.length === 1 ? "" : "s"}.`];
  if (chats > 0) parts.push(chatSendMissing);
  return parts.join(" ");
}

/** Whether the draft is worth sending: any text that isn't whitespace. */
export const canSend = (text: string): boolean => text.trim().length > 0;

/**
 * Whether a CLI that just started waiting takes the box's focus: one of the chosen targets, or any CLI while none is chosen
 * (the person answers whoever needs them from the box).
 */
export function focusesBox(freshWaiting: readonly string[], targets: ReadonlySet<string>): boolean {
  return freshWaiting.some((key) => targets.size === 0 || targets.has(key));
}

/** WPF's Enter-queues rule: Enter sends, Shift+Enter is a newline, and IME composition never sends. */
export const sendsOnKey = (key: { readonly key: string; readonly shiftKey: boolean; readonly isComposing?: boolean }): boolean =>
  key.key === "Enter" && !key.shiftKey && key.isComposing !== true;
