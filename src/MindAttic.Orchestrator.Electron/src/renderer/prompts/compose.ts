import type { ChatAttachment, ChatSendParams } from "../../shared/chat-contract";
import type { TabsSlice } from "../notices/toastBridge";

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

/** The chosen CLIs by kind, in `all`'s order: the terminal ids cmd.prompts.queue queues on, and the chats chat.send goes to. */
export function splitTargets(chosen: ReadonlySet<string>, all: readonly ComposeTarget[]): { terminals: string[]; chats: ComposeTarget[] } {
  const picked = all.filter((target) => chosen.has(target.id));
  return { terminals: picked.filter((t) => t.kind === "terminal").map((t) => t.id), chats: picked.filter((t) => t.kind === "chat") };
}

/** A blob's bytes in base64, as cmd.prompts.queue and chat.send take a pasted image. */
export async function base64Of(blob: Blob): Promise<string> {
  const bytes = new Uint8Array(await blob.arrayBuffer());
  let binary = "";
  for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(binary);
}

/** A pasted image as cmd.prompts.queue takes it: named by its [Image #k] placeholder. */
export interface PastedImage {
  readonly name: string;
  readonly mime: string;
  readonly dataBase64: string;
  readonly bytes: number;
}

/** What chat.send did for one chosen chat CLI: sent, or why not. */
export interface ChatSendOutcome {
  readonly id: string;
  readonly problem: string | null;
}

/** Sends the draft to every chosen chat CLI through ChatHost's chat.send at once; one refusing doesn't stop the others. */
export function sendToChats(
  send: (params: ChatSendParams) => Promise<unknown>,
  chats: readonly ComposeTarget[],
  text: string,
  attachments: readonly ChatAttachment[] | undefined,
): Promise<ChatSendOutcome[]> {
  return Promise.all(
    chats.map((chat) =>
      send({ chatId: chat.id, text, attachments }).then(
        () => ({ id: chat.id, problem: null }),
        (error: unknown) => ({ id: chat.id, problem: `Not sent to ${chat.label}: ${error instanceof Error ? error.message : String(error)}` }),
      ),
    ),
  );
}

const plural = (count: number, noun: string): string => `${String(count)} ${noun}${count === 1 ? "" : "s"}`;

/**
 * What the box says after a send: how many terminal CLIs it was queued on (or why on none) and how many chat CLIs it was
 * sent to, with why each chat that refused it did.
 */
export function sendResultText(
  queued: { readonly queued: readonly string[]; readonly problems: readonly string[] } | undefined,
  chats: readonly ChatSendOutcome[],
): string {
  const parts: string[] = [];
  if (queued) parts.push(...(queued.problems.length > 0 ? queued.problems : [`Queued on ${plural(queued.queued.length, "CLI")}.`]));
  const sent = chats.filter((chat) => chat.problem === null).length;
  if (sent > 0) parts.push(`Sent to ${plural(sent, "chat")}.`);
  for (const chat of chats) if (chat.problem !== null) parts.push(chat.problem);
  return parts.join(" ");
}

/** Whether the draft went anywhere, so the box clears it. */
export const sentAnywhere = (queued: { readonly queued: readonly string[] } | undefined, chats: readonly ChatSendOutcome[]): boolean =>
  (queued?.queued.length ?? 0) > 0 || chats.some((chat) => chat.problem === null);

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

/** A key the compose box hands to its CLI, as cmd.term.key takes it. */
export interface PassedKey {
  readonly sessionId: string;
  readonly key: string;
  readonly shift: boolean;
  readonly ctrl: boolean;
}

const passedKeys = new Set(["Enter", "Escape", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"]);

/**
 * WPF's passthrough (PromptComposeText_PreviewKeyDown, ComposeKeys.Passthrough): while the draft has no text and no images and
 * the one chosen CLI is a terminal this machine hosts (cmd.term.key reaches no other node's tab), Enter, Esc, the arrows, Tab,
 * Shift+Tab and Ctrl+C go to that CLI; letters and digits never do, so a prompt can start with "yes" or "3". Undefined when the
 * box keeps the key.
 */
export function passthroughKey(
  event: { readonly key: string; readonly shiftKey: boolean; readonly ctrlKey: boolean; readonly altKey: boolean; readonly metaKey: boolean; readonly isComposing?: boolean },
  draft: { readonly text: string; readonly images: number },
  chosen: readonly ComposeTarget[],
  tabs: TabsSlice | undefined,
): PassedKey | undefined {
  if (draft.text.length > 0 || draft.images > 0 || event.isComposing === true || event.altKey || event.metaKey) return undefined;
  const [only] = chosen;
  if (chosen.length !== 1 || only?.kind !== "terminal") return undefined;
  if (!(tabs?.logins ?? []).some((login) => login.tabs.some((tab) => tab.id === only.id && tab.node === null))) return undefined;
  const sessionId = only.id;
  if (!event.ctrlKey && (event.key === "Tab" || (!event.shiftKey && passedKeys.has(event.key))))
    return { sessionId, key: event.key, shift: event.shiftKey, ctrl: false };
  if (event.ctrlKey && !event.shiftKey && event.key.toLowerCase() === "c") return { sessionId, key: "c", shift: false, ctrl: true };
  return undefined;
}
