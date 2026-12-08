// Open Project opens the ticked repos on a login through cmd.cli.new (M.ORCH-T3742). Run only when the owner asks:
// npm run test:e2e, after npx mindattic-electron build.
import type { Page } from "@playwright/test";
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const window5 = { used: 10, resetAt: null, bar: 10, band: "low" };
const logins = {
  logins: [{ email: "ryan@example.com", displayName: "Ryan", color: null, signedIn: true, locked: false, off: false, fiveHour: window5, weekly: window5, billing: null, org: null }],
};
const tile = (name: string) => ({ name, path: `D:/Projects/MindAttic/${name}`, state: "dormant", openTickets: 0, tokensToday: 0, tokensText: "", stateLabel: "", subtitle: "", headline: "" });
const repos = { repos: [tile("MindAttic.Orchestrator"), tile("MindAttic.Tickets"), tile("GTFO.EZ")], queue: [] };

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: { state: { logins, repos }, methods: { "cmd.cli.new": () => true } },
});

const openDialog = async (window: Page) => {
  await window.getByRole("menubar", { name: "Application menu" }).getByRole("menuitem", { name: "Projects", exact: true }).click();
  await window.getByRole("menuitem", { name: "Open Project…", exact: true }).click();
  return window.getByRole("dialog", { name: "Open Project" });
};

test("Open Project lists the repos and filters them by name", async ({ window }) => {
  const dialog = await openDialog(window);
  const tree = dialog.getByRole("tree", { name: "Projects" });
  await expect(tree.getByRole("treeitem", { name: /EZ/ })).toBeVisible();
  await expect(tree.getByRole("treeitem", { name: /General Prompt/ })).toBeVisible();
  await dialog.getByRole("textbox", { name: "Filter" }).fill("tick");
  await expect(tree.getByRole("treeitem", { name: /Tickets/ })).toBeVisible();
  await expect(tree.getByRole("treeitem", { name: /EZ/ })).toHaveCount(0);
  await expect(dialog.getByRole("button", { name: "Refresh" })).toBeDisabled();
});

test("Add opens every ticked repo on the login", async ({ window, fakeHost }) => {
  const dialog = await openDialog(window);
  await expect(dialog.getByRole("button", { name: "Add" })).toBeDisabled();
  await dialog.getByRole("tree", { name: "Projects" }).getByRole("treeitem", { name: /EZ/ }).getByRole("checkbox").check();
  await dialog.getByRole("button", { name: "Add" }).click();
  const call = await fakeHost.calls.waitFor("cmd.cli.new");
  expect(call.params).toEqual({ login: "ryan@example.com", repo: "GTFO.EZ" });
  await expect(dialog).toBeHidden();
});
