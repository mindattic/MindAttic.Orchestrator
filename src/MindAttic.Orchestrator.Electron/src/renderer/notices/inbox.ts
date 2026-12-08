import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import type { OrchestratorRoute } from "../../shared/deeplink";

export type InboxSlice = StateOf<typeof contract, "inbox">;
export type InboxRow = InboxSlice["rows"][number];
export type NotificationsSlice = StateOf<typeof contract, "notifications">;
export type ToastItem = NotificationsSlice["toasts"][number];
export type InboxAction = "approve" | "clear" | "release" | "delegate" | "workNow" | "approveAddition" | "declineAddition";

/** One of an inbox row's buttons, as WPF's Inbox row shows them. */
export interface InboxButton {
  readonly action: InboxAction;
  readonly label: string;
  readonly tip: string;
  readonly primary: boolean;
  readonly name: string;
}

/** The row's buttons in WPF's order: a ticket's Approve, Clear, Release, Work it now; an addition's Approve and Decline. Delegate has its own picker. */
export function inboxButtons(row: InboxRow): InboxButton[] {
  const buttons: InboxButton[] = [];
  if (row.isTicket) {
    if (row.canApprove) buttons.push({ action: "approve", label: "Approve", tip: "Approve it for work", primary: true, name: `Approve ${row.id}` });
    if (row.canClearWaiting)
      buttons.push({ action: "clear", label: "Clear", tip: "Take the waiting-on-owner label off it", primary: true, name: `Clear ${row.id}` });
    if (row.canRelease) buttons.push({ action: "release", label: "Release", tip: "Put it back in the queue", primary: false, name: `Release ${row.id}` });
    if (row.canWorkNow)
      buttons.push({
        action: "workNow",
        label: "Work it now",
        tip: "Approve (or clear) it, then start it at once if it's workable",
        primary: false,
        name: `Work ${row.id} now`,
      });
  }
  if (row.canAnswerAddition) {
    buttons.push({ action: "approveAddition", label: "Approve", tip: "Let it join the milestone", primary: true, name: `Approve: ${row.title}` });
    buttons.push({
      action: "declineAddition",
      label: "Decline",
      tip: "Keep it off the milestone; it stays a ticket of its own",
      primary: false,
      name: `Decline: ${row.title}`,
    });
  }
  return buttons;
}

/** Whether the row shows WPF's Delegate picker and button. */
export const canDelegate = (row: InboxRow): boolean => row.isTicket && row.canDelegate;

/** A Dashboard menu label with its badge, as WPF's "Inbox (3)"; the bare label with none. */
export const badgeLabel = (label: string, badge: string | undefined): string => (badge ? `${label} (${badge})` : label);

/** What the Inbox says after an act: Core's message, then what the host would still have done (the Queue's Release or Start). */
export function actResultText(result: { readonly message: string; readonly release?: string; readonly start?: string }): string {
  const parts = result.message ? [result.message] : [];
  if (result.release) parts.push(`Releasing ${result.release} waits on the Queue's Release (M.ORCH-T4047).`);
  if (result.start) parts.push(`Starting ${result.start} waits on the Queue's Start (M.ORCH-T4047).`);
  return parts.join(" ");
}

/** Where a notification's title goes, as WPF's OpenToast: its CLI's tab, else its ticket, else nowhere. */
export function toastItemRoute(row: Pick<ToastItem["row"], "tab" | "ticket">): OrchestratorRoute | undefined {
  if (row.tab) return { kind: "cli", tabId: row.tab };
  if (row.ticket) return { kind: "tickets", id: row.ticket };
  return undefined;
}

/** The toast's kind for its accent light: working, waiting, tickets, quiet or over, anything else other (WPF's toast accents). */
export function toastLight(kind: string): string {
  return ["working", "waiting", "tickets", "quiet", "over"].includes(kind) ? kind : "other";
}
