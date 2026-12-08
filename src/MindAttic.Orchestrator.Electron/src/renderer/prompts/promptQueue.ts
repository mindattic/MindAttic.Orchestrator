import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** UiHost's `prompts` state: every CLI's queue in delivery order. */
export type PromptsSlice = StateOf<typeof contract, "prompts">;
export type PromptQueue = PromptsSlice["queues"][number];
export type QueuedPrompt = PromptQueue["items"][number];
export type QueuedImage = QueuedPrompt["images"][number];

/** A drop of one queued prompt on another row, as the kit's ListView reports it. */
export interface QueueDrop {
  readonly keys: readonly string[];
  readonly target: string;
  readonly position: "before" | "after" | "inside";
}

/** Whether `item` may still be moved, removed or sent next: an item being sent is read-only (WPF's PromptQueueModel.CanChange). */
export const canChange = (item: QueuedPrompt): boolean => !item.isSending;

/**
 * The index cmd.prompts.reorder takes for a drop: the dragged item's place among the others (0 is first), or undefined when the
 * drop moves nothing or the dragged item is sending.
 */
export function dropIndex(items: readonly QueuedPrompt[], drop: QueueDrop): number | undefined {
  const id = drop.keys[0];
  const dragged = items.find((item) => item.id === id);
  if (!dragged || !canChange(dragged) || drop.keys.length !== 1 || id === drop.target) return undefined;
  const others = items.filter((item) => item.id !== id);
  const at = others.findIndex((item) => item.id === drop.target);
  if (at < 0) return undefined;
  const index = at + (drop.position === "after" ? 1 : 0);
  return index === items.indexOf(dragged) ? undefined : index;
}

/** The index cmd.prompts.reorder takes to move `id` `by` places (negative is earlier); undefined at either end (Alt+Up, Alt+Down). */
export function stepIndex(items: readonly QueuedPrompt[], id: string, by: number): number | undefined {
  const at = items.findIndex((item) => item.id === id);
  const item = items[at];
  if (!item || !canChange(item)) return undefined;
  const index = at + by;
  return index < 0 || index >= items.length ? undefined : index;
}

/** The queue's selected item while it may still change: what Alt+Up, Alt+Down, F2 and Delete act on. */
export function chosenItem(items: readonly QueuedPrompt[], selected: string | undefined): QueuedPrompt | undefined {
  const item = items.find((entry) => entry.id === selected);
  return item && canChange(item) ? item : undefined;
}

/** The text an edit of `item` sends (cmd.prompts.edit), as WPF's PromptQueueModel.Edit: none when the draft is blank or unchanged. */
export function editedText(item: QueuedPrompt, draft: string): string | undefined {
  return draft.trim() === "" || draft === item.text ? undefined : draft;
}

export interface QueueMenuItem {
  readonly id: "edit" | "cancel";
  readonly label: string;
  readonly accelerator: string;
  readonly enabled: boolean;
  readonly toolTip: string;
}

/** A queued prompt's context menu, as WPF's PromptQueueList_ContextMenuOpening: Edit (F2) and Cancel (Del). */
export function queueMenu(item: QueuedPrompt): readonly QueueMenuItem[] {
  const changeable = canChange(item);
  return [
    {
      id: "edit",
      label: "Edit",
      accelerator: "F2",
      enabled: changeable,
      toolTip: changeable ? "Change this prompt's text before it's sent" : "Being sent now; it can no longer be changed",
    },
    {
      id: "cancel",
      label: "Cancel",
      accelerator: "Delete",
      enabled: changeable,
      toolTip: changeable ? "Take this prompt out of the queue before it's sent" : "Being sent now; it can no longer be cancelled",
    },
  ];
}

/** "PNG · 34 KB": an attached image's caption under its thumbnail. */
export function imageLabel(image: QueuedImage): string {
  const kb = Math.max(1, Math.round(image.bytes / 1024));
  return `${image.ext.replace(/^\./, "").toUpperCase()} · ${kb.toLocaleString("en-US")} KB`;
}

/** The row's tooltip: the whole text, or why it can no longer change. */
export const itemToolTip = (item: QueuedPrompt): string =>
  item.isSending ? "Being sent now; it can no longer be changed" : item.text;

type TabsSlice = StateOf<typeof contract, "tabs">;

/** The queue's heading: its CLI tab's title and login, or the session id when no open tab has it. */
export function queueTitle(sessionId: string, tabs: TabsSlice | undefined): string {
  for (const login of tabs?.logins ?? []) {
    const tab = login.tabs.find((entry) => entry.id === sessionId);
    if (tab) return `${tab.title} · ${login.login}`;
  }
  return sessionId;
}
