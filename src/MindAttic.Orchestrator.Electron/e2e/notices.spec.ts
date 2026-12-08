// Toasts and the notices view in the built app (M.ORCH-T3732). Run only when the owner asks: npm run test:e2e, after
// npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const notices = {
  notices: [
    { isError: true, text: "SQL Server is down", detail: "Start it from Services.", id: "sql" },
    { isError: false, text: "Disk is nearly full", detail: "", id: "" },
  ],
  countText: "2",
  level: "error",
  toolTip: "1 problem and 1 warning",
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: {
    state: { notices },
    methods: { "cmd.notices.dismiss": () => true, "cmd.notifications.markRead": () => true },
  },
});

test("event.toast shows a toast whose Dismiss marks it read", async ({ window, fakeHost }) => {
  fakeHost.emit("toast", {
    id: "t1",
    title: "Tickets waiting",
    text: "3 tickets in MindAttic.Orchestrator",
    kind: "tickets",
    at: "2026-12-08T00:00:00Z",
    tab: "tab-1",
  });
  await expect(window.getByText("3 tickets in MindAttic.Orchestrator")).toBeVisible();
  await window.getByRole("button", { name: "Dismiss", exact: true }).click();
  const call = await fakeHost.calls.waitFor("cmd.notifications.markRead");
  expect(call.params).toEqual({ ids: ["t1"] });
});

test("a toast's Open goes to the CLI that raised it", async ({ window, fakeHost }) => {
  fakeHost.emit("toast", {
    id: "t2",
    title: "Waiting",
    text: "Needs you",
    kind: "waiting",
    at: "2026-12-08T00:00:00Z",
    tab: "tab-1",
  });
  await window.getByRole("button", { name: "Open", exact: true }).click();
  await expect(window).toHaveURL(/#\/code\/cli\/tab-1$/);
  await fakeHost.calls.waitFor(
    "cmd.notifications.markRead",
    (c) => JSON.stringify(c.params) === JSON.stringify({ ids: ["t2"] }),
  );
});

test("the notices view lists each notice and dismisses the one Core lets go", async ({ window, fakeHost }) => {
  await window.getByTestId("notices-status").click();
  const view = window.getByRole("dialog", { name: "Notifications" });
  await expect(view.getByText("SQL Server is down")).toBeVisible();
  await expect(view.getByText("Disk is nearly full")).toBeVisible();
  await expect(view.getByRole("button", { name: "Dismiss" })).toHaveCount(1);
  await view.getByRole("button", { name: "Dismiss" }).click();
  const call = await fakeHost.calls.waitFor("cmd.notices.dismiss");
  expect(call.params).toEqual({ id: "sql", text: "SQL Server is down" });
});
