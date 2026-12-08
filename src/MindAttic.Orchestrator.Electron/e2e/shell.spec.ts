// The Orchestrator frame's contributions and routes in the built app (M.ORCH-T3721). Run only when the owner asks:
// npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const tabs = {
  logins: [
    {
      login: "someone@example.com",
      tabs: [
        { id: "tab-1", kind: "terminal", title: "MindAttic.Orchestrator", status: "busy", color: null, order: "a", node: null, provider: null, repo: "MindAttic.Orchestrator" },
      ],
    },
  ],
  pendingMoves: [],
};

test.use({ appPath: ".", appName: "MindAttic.Orchestrator", fakeHostOptions: { state: { tabs } } });

test("the menu bar has the dashboard's menus", async ({ window }) => {
  const bar = window.getByRole("menubar", { name: "Application menu" });
  for (const label of ["Dashboard", "Projects", "Git", "Settings", "Shells"]) {
    await expect(bar.getByRole("menuitem", { name: label, exact: true })).toBeVisible();
  }
});

test("cli, login and panel routes show their pages", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/cli/tab-1"));
  await expect(window.getByRole("group", { name: "MindAttic.Orchestrator" })).toBeVisible();
  await window.evaluate(() => (location.hash = "#/code/login/someone%40example.com"));
  await expect(window.getByText("1 CLI", { exact: true })).toBeVisible();
  await window.evaluate(() => (location.hash = "#/code/panel/inbox"));
  await expect(window.getByText("Inbox", { exact: true })).toBeVisible();
  await window.evaluate(() => (location.hash = "#/code/panel/nope"));
  await expect(window.getByText("No such panel")).toBeVisible();
});

test("Dashboard > Inbox opens the inbox panel", async ({ window }) => {
  await window.getByRole("menubar", { name: "Application menu" }).getByRole("menuitem", { name: "Dashboard", exact: true }).click();
  await window.getByRole("menuitem", { name: "Inbox", exact: true }).click();
  await expect(window).toHaveURL(/#\/code\/panel\/inbox$/);
});
