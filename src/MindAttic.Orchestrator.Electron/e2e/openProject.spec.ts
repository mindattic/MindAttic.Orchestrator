// Open Project opens the ticked repos on a login through cmd.project.open (M.ORCH-T3742, M.ORCH-T4053). Run only when the owner asks:
// npm run test:e2e, after npx mindattic-electron build.
import type { Page } from "@playwright/test";
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const window5 = { used: 10, resetAt: null, bar: 10, band: "low" };
const logins = {
  logins: [{ email: "ryan@example.com", displayName: "Ryan", color: null, signedIn: true, locked: false, off: false, fiveHour: window5, weekly: window5, billing: null, org: null }],
};
const project = (name: string) => ({ name, path: `D:/Projects/MindAttic/${name}`, notCloned: false });
const projects = { projects: [project("MindAttic.Orchestrator"), project("MindAttic.Tickets"), project("GTFO.EZ")], loaded: true, emptyReason: null };

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: { state: { logins, projects }, methods: { "cmd.project.open": () => true, "cmd.projects.refresh": () => true } },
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
});

test("Refresh reads the roster again for the login", async ({ window, fakeHost }) => {
  const dialog = await openDialog(window);
  await dialog.getByRole("button", { name: "Refresh" }).click();
  const call = await fakeHost.calls.waitFor("cmd.projects.refresh");
  expect(call.params).toEqual({ login: "ryan@example.com" });
});

test("Add opens every ticked repo on the login", async ({ window, fakeHost }) => {
  const dialog = await openDialog(window);
  await expect(dialog.getByRole("button", { name: "Add" })).toBeDisabled();
  await dialog.getByRole("tree", { name: "Projects" }).getByRole("treeitem", { name: /EZ/ }).getByRole("checkbox").check();
  await dialog.getByRole("button", { name: "Add" }).click();
  const call = await fakeHost.calls.waitFor("cmd.project.open");
  expect(call.params).toEqual({ login: "ryan@example.com", repo: "GTFO.EZ", kind: "Claude" });
  await expect(dialog).toBeHidden();
});
