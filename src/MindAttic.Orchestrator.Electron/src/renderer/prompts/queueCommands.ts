import type { CommandContribution } from "@mindattic/electron-shell";
import { chosenItem, stepIndex, type QueuedPrompt } from "./promptQueue";

/** One shown queue as its commands see it: its items, the selected one and the calls that change it. */
export interface QueueTarget {
  readonly items: readonly QueuedPrompt[];
  readonly selected: string | undefined;
  readonly moveTo: (item: QueuedPrompt, index: number | undefined) => void;
  readonly cancel: (item: QueuedPrompt) => void;
  readonly edit: (item: QueuedPrompt) => void;
}

const shown = new Map<string, QueueTarget>();

/** Gives the queue commands the shown queue of `sessionId` (its list carries data-queue); the return takes it back. */
export function showQueue(sessionId: string, target: QueueTarget): () => void {
  shown.set(sessionId, target);
  return () => {
    if (shown.get(sessionId) === target) shown.delete(sessionId);
  };
}

/** The focused queue and its selected item, when that item may still change; none while a row's text is being edited. */
const chosen = (): { readonly queue: QueueTarget; readonly item: QueuedPrompt } | undefined => {
  const focused = document.activeElement;
  if (focused instanceof HTMLInputElement) return undefined;
  const sessionId = focused?.closest("[data-queue]")?.getAttribute("data-queue");
  const queue = sessionId ? shown.get(sessionId) : undefined;
  const item = queue && chosenItem(queue.items, queue.selected);
  return queue && item ? { queue, item } : undefined;
};

const rowChosen = (): boolean => chosen() !== undefined;

const step = (by: 1 | -1) => (): void => {
  const at = chosen();
  if (at) at.queue.moveTo(at.item, stepIndex(at.queue.items, at.item.id, by));
};

/** The prompt queue's keys, as WPF's PromptQueueList_PreviewKeyDown: they apply while a queue's list has focus. */
export const queueCommands: readonly CommandContribution[] = [
  {
    id: "orchestrator.queue.moveUp",
    title: "Move the queued prompt up",
    category: "Prompt queue",
    accelerator: "Alt+Up",
    scope: "page",
    when: rowChosen,
    run: step(-1),
  },
  {
    id: "orchestrator.queue.moveDown",
    title: "Move the queued prompt down",
    category: "Prompt queue",
    accelerator: "Alt+Down",
    scope: "page",
    when: rowChosen,
    run: step(1),
  },
  {
    id: "orchestrator.queue.edit",
    title: "Edit the queued prompt",
    category: "Prompt queue",
    accelerator: "F2",
    scope: "page",
    when: rowChosen,
    run: () => {
      const at = chosen();
      if (at) at.queue.edit(at.item);
    },
  },
  {
    id: "orchestrator.queue.cancel",
    title: "Cancel the queued prompt",
    category: "Prompt queue",
    accelerator: "Delete",
    scope: "page",
    when: rowChosen,
    run: () => {
      const at = chosen();
      if (at) at.queue.cancel(at.item);
    },
  },
];
