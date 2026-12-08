import type { TabsSlice } from "../notices/toastBridge";

/** Why Send is off: no contract command queues a composed prompt yet. */
export const queueCommandMissing = "Sending waits on cmd.prompts.queue in UiHost (M.ORCH-T4050)";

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
