import type { EventOf, StateOf } from "@mindattic/electron-bridge/contract";
import type { ToastKind } from "@mindattic/electron-react";
import type contract from "@mindattic/orchestrator-contract";
import type { OrchestratorRoute } from "../../shared/deeplink";

/** UiHost's `event.toast`: one shared toast a tab raised (Core's NoticesModel). */
export type ToastEvent = EventOf<typeof contract, "toast">;
export type TabsSlice = StateOf<typeof contract, "tabs">;
export type NoticesSlice = StateOf<typeof contract, "notices">;
export type StatusNotice = NoticesSlice["notices"][number];

/** The kit toast look for a toast's kind (working, waiting, tickets, quiet, over or other). */
export function toastKindOf(kind: string): ToastKind {
  switch (kind) {
    case "over":
      return "error";
    case "waiting":
      return "warning";
    case "quiet":
      return "success";
    default:
      return "info";
  }
}

/** How long the toast shows in ms: its lifetime in seconds, or undefined for the kit's default. */
export function toastDuration(lifetime: number | undefined): number | undefined {
  return lifetime === undefined || lifetime <= 0 ? undefined : Math.round(lifetime * 1000);
}

/** Where the toast's Open goes: the CLI tab that raised it, else nowhere. */
export function toastRoute(toast: Pick<ToastEvent, "tab">): OrchestratorRoute | undefined {
  return toast.tab ? { kind: "cli", tabId: toast.tab } : undefined;
}

/**
 * The CLIs that started waiting since `before`, oldest wait first as the waiting slice lists them. The first read
 * (`before` undefined) raises none, so opening the app does not replay every wait already shown in the dashboard.
 */
export function newlyWaiting(before: ReadonlySet<string> | undefined, keys: readonly string[]): string[] {
  return before ? keys.filter((key) => !before.has(key)) : [];
}

export interface WaitingNotice {
  readonly title: string;
  readonly body: string;
  readonly route: OrchestratorRoute;
}

/** The desktop notification for waiting CLI `key`, named by its tab when the tabs slice has it; a click opens that CLI. */
export function waitingNotice(key: string, tabs: TabsSlice | undefined): WaitingNotice {
  for (const login of tabs?.logins ?? []) {
    const tab = login.tabs.find((t) => t.id === key);
    if (tab)
      return {
        title: `${tab.repo ?? tab.title} is waiting on you`,
        body: login.login,
        route: { kind: "cli", tabId: key },
      };
  }
  return { title: "A CLI is waiting on you", body: "Open it to answer.", route: { kind: "cli", tabId: key } };
}

/**
 * What the bell's history must do so every host shows the same shared toasts (M.ORCH-T4605): each alive shared toast it has
 * not recorded yet is added, and each it recorded that is no longer alive (opened or dismissed in any frontend, or expired)
 * is marked read. `known` maps a shared toast id to the history entry recorded for it.
 */
export function sharedToastChanges(
  known: ReadonlyMap<string, string>,
  alive: readonly string[],
): { readonly add: readonly string[]; readonly read: readonly string[] } {
  const aliveSet = new Set(alive);
  return {
    add: alive.filter((id) => !known.has(id)),
    read: [...known.keys()].filter((id) => !aliveSet.has(id)),
  };
}

/** The notices view's tone for a notice: red errors, orange warnings. */
export function noticeTone(notice: Pick<StatusNotice, "isError">): "bad" | "warn" {
  return notice.isError ? "bad" : "warn";
}

/** A notice can be dismissed only when Core gave it an id to keep the dismissal under. */
export function canDismiss(notice: Pick<StatusNotice, "id">): boolean {
  return notice.id.length > 0;
}

/** Every message and its detail, as the notices window's Copy all puts them on the clipboard. */
export function noticesText(notices: readonly Pick<StatusNotice, "text" | "detail">[]): string {
  return notices.map((n) => (n.detail ? `${n.text}\n${n.detail}` : n.text)).join("\n\n");
}
