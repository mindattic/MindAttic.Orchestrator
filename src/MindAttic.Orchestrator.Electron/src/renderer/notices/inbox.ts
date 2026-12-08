import type { MenuItemModel } from "@mindattic/electron-bridge";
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

/** The menu item, and its submenu's, with badgeLabel as the label of each whose id has a badge in `badges`. */
export function badgeMenuItem(item: MenuItemModel, badges: Readonly<Record<string, string | undefined>>): MenuItemModel {
  const badge = item.id === undefined ? undefined : badges[item.id];
  return {
    ...item,
    ...(badge && item.label !== undefined ? { label: badgeLabel(item.label, badge) } : {}),
    ...(item.submenu ? { submenu: item.submenu.map((child) => badgeMenuItem(child, badges)) } : {}),
  };
}

/** What the Inbox says after an act: Core's message, then the line of the Queue's Release or Start it led to, if any. */
export const actResultText = (result: { readonly message: string }, queued?: string): string =>
  [result.message, queued].filter(Boolean).join(" ");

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
