// The Inbox and Notifications modals (M.ORCH-T3733). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { actResultText, badgeLabel, badgeMenuItem, canDelegate, inboxButtons, toastItemRoute, toastLight, type InboxRow } from "../src/renderer/notices/inbox.ts";

const row = (over: Partial<InboxRow> = {}): InboxRow => ({
  key: "k",
  rawKind: "approval",
  kind: "Approve",
  id: "M.ORCH-T1",
  title: "A ticket",
  ticketId: "M.ORCH-T1",
  where: "MindAttic.Orchestrator",
  action: "tickets ticket approve M.ORCH-T1",
  milestoneId: null,
  milestoneItem: null,
  assignee: null,
  isTicket: true,
  accessibleName: "Approve M.ORCH-T1",
  canApprove: false,
  canClearWaiting: false,
  canRelease: false,
  canWorkNow: false,
  canDelegate: false,
  canAnswerAddition: false,
  ...over,
});

void test("badge counts read as WPF's menu labels", () => {
  assert.equal(badgeLabel("Inbox", "3"), "Inbox (3)");
  assert.equal(badgeLabel("Notifications", "99+"), "Notifications (99+)");
  assert.equal(badgeLabel("Inbox", ""), "Inbox");
  assert.equal(badgeLabel("Inbox", undefined), "Inbox");
});

void test("a ticket row's buttons follow what Core lets it do, in WPF's order", () => {
  const all = row({ canApprove: true, canClearWaiting: true, canRelease: true, canWorkNow: true });
  assert.deepEqual(inboxButtons(all).map((b) => b.action), ["approve", "clear", "release", "workNow"]);
  assert.deepEqual(inboxButtons(row()), []);
  assert.equal(canDelegate(row({ canDelegate: true })), true);
  assert.equal(canDelegate(row({ canDelegate: true, isTicket: false })), false);
});

void test("an addition answers Approve or Decline, and a non-ticket row has no ticket buttons", () => {
  const addition = row({ isTicket: false, canAnswerAddition: true, canApprove: true });
  assert.deepEqual(inboxButtons(addition).map((b) => b.action), ["approveAddition", "declineAddition"]);
});

void test("an act's result says Core's line, then the queue's", () => {
  assert.equal(actResultText({ message: "Approved." }), "Approved.");
  assert.equal(actResultText({ message: "" }, "M.ORCH-T1 is back in the queue."), "M.ORCH-T1 is back in the queue.");
  assert.equal(actResultText({ message: "Approved." }, "Started M.ORCH-T2 in A."), "Approved. Started M.ORCH-T2 in A.");
});

void test("opening a notification goes to its tab, else its ticket; mark-read covers dismiss and open", () => {
  assert.deepEqual(toastItemRoute({ tab: "term-1", ticket: "M.ORCH-T1" }), { kind: "cli", tabId: "term-1" });
  assert.deepEqual(toastItemRoute({ tab: null, ticket: "M.ORCH-T1" }), { kind: "tickets", id: "M.ORCH-T1" });
  assert.equal(toastItemRoute({ tab: null, ticket: null }), undefined);
  assert.equal(toastLight("waiting"), "waiting");
  assert.equal(toastLight("strange"), "other");
});

void test("a menu's badged items read as WPF's Dashboard menu, the rest as they were (M.ORCH-T4049)", () => {
  const dashboard = {
    label: "Dashboard",
    submenu: [{ id: "inbox", label: "Inbox" }, { id: "notifications", label: "Notifications" }, { type: "separator" as const }, { id: "plans", label: "Plans" }],
  };
  assert.deepEqual(badgeMenuItem(dashboard, { inbox: "3", notifications: "" }), {
    label: "Dashboard",
    submenu: [{ id: "inbox", label: "Inbox (3)" }, { id: "notifications", label: "Notifications" }, { type: "separator" }, { id: "plans", label: "Plans" }],
  });
  assert.deepEqual(badgeMenuItem(dashboard, {}), dashboard);
});
