// The Inbox and Notifications modals in the built app (M.ORCH-T3733). Run only when the owner asks: npm run test:e2e, after
// npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const inbox = {
  rows: [
    {
      key: "approval|M.ORCH-T1",
      rawKind: "approval",
      kind: "Approve",
      id: "M.ORCH-T1",
      title: "Make the wall faster",
      ticketId: "M.ORCH-T1",
      where: "MindAttic.Orchestrator",
      action: "tickets ticket approve M.ORCH-T1",
      milestoneId: null,
      milestoneItem: null,
      assignee: null,
      isTicket: true,
      accessibleName: "Approve M.ORCH-T1: Make the wall faster",
      canApprove: true,
      canClearWaiting: false,
      canRelease: false,
      canWorkNow: true,
      canDelegate: false,
      canAnswerAddition: false,
    },
  ],
  badge: "1",
  toolTip: "1 thing waiting on you",
  title: "Inbox (1)",
};

const notifications = {
  toasts: [
    {
      id: "t1",
      row: { title: "Orchestrator needs you", text: "It asked a question", kind: "waiting", at: "2026-12-08T00:00:00Z", lifetime: null, repo: null, ticket: null, tab: "tab-1", peer: null },
    },
  ],
  badge: "1",
  title: "Notifications (1)",
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: {
    state: { inbox, notifications },
    methods: {
      "cmd.inbox.act": () => ({ message: "Approved M.ORCH-T1.", changed: true }),
      "cmd.notifications.markRead": () => true,
    },
  },
});

test("the badges count the inbox and the notifications", async ({ window }) => {
  await expect(window.getByTestId("inbox-badge")).toHaveText("Inbox (1)");
  await expect(window.getByTestId("notifications-badge")).toHaveText("Notifications (1)");
});

test("an inbox row's Approve acts through cmd.inbox.act and shows Core's message", async ({ window, fakeHost }) => {
  await window.getByTestId("inbox-badge").click();
  await window.getByRole("button", { name: "Approve M.ORCH-T1" }).click();
  const call = await fakeHost.calls.waitFor("cmd.inbox.act");
  expect(call.params).toEqual({ id: "M.ORCH-T1", action: "approve" });
  await expect(window.getByRole("status")).toHaveText("Approved M.ORCH-T1.");
});

test("a notification's title marks it read and opens its CLI", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/notifications"));
  await window.getByRole("button", { name: "Open: Orchestrator needs you" }).click();
  const call = await fakeHost.calls.waitFor("cmd.notifications.markRead");
  expect(call.params).toEqual({ ids: ["t1"] });
  await expect.poll(() => window.evaluate(() => location.hash)).toContain("/code/cli/tab-1");
});
