// A login's tab strip in the built app (M.ORCH-T3725). Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const tab = (id: string, title: string, status: string) => ({ id, kind: "chat", title, status, color: null, order: id, node: null, provider: null, repo: null });

const tabs = {
  logins: [{ login: "someone@example.com", tabs: [tab("tab-1", "Orchestrator", "busy"), tab("tab-2", "Tickets", "asking")] }],
  pendingMoves: [],
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: {
    state: { tabs, presence: { viewers: { "tab-1": [{ machine: "pc2", name: "Laptop", colour: null }] } } },
    methods: { "cmd.tab.setColour": () => true },
  },
});

test("the login's tabs show with their badges, the waiting one blinking", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/login/someone%40example.com"));
  const strip = window.getByRole("tablist", { name: "someone@example.com CLIs" });
  await expect(strip.getByRole("tab", { name: /Orchestrator/ })).toBeVisible();
  await expect(strip.locator(".orch-tab-label--blink")).toHaveText("Tickets");
  await expect(strip.locator(".orch-badge--busy")).toHaveCount(1);
  await expect(strip.locator(".orch-badge--asking")).toHaveCount(1);
});

test("a tab opens its CLI and shows who is watching it", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/login/someone%40example.com"));
  await window.getByRole("tab", { name: /Orchestrator/ }).click();
  await expect(window).toHaveURL(/#\/code\/cli\/tab-1$/);
  await expect(window.getByRole("status", { name: "Remote viewers" })).toContainText("Being watched on Laptop");
});

test("F2 renames the tab through cmd.tab.rename", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/cli/tab-1"));
  await window.getByRole("tab", { name: /Orchestrator/ }).press("F2");
  const field = window.getByRole("textbox", { name: "Name" });
  await field.fill("Renamed");
  await window.getByRole("button", { name: "Rename" }).click();
  const call = await fakeHost.calls.waitFor("cmd.tab.rename");
  expect(call.params).toEqual({ tabId: "tab-1", title: "Renamed" });
});

test("a tab's Change Color sends the swatch picked through cmd.tab.setColour (M.ORCH-T4283)", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/login/someone%40example.com"));
  await window.getByRole("tab", { name: /Orchestrator/ }).click({ button: "right" });
  await window.getByRole("menu", { name: "CLI tab" }).getByRole("menuitem", { name: "Change Color" }).click();
  await expect(window.getByRole("menuitemcheckbox", { name: "Follow its login's colour" })).toBeChecked();
  await window.getByRole("menuitemcheckbox", { name: "Blue (#1565C0)" }).click();
  expect((await fakeHost.calls.waitFor("cmd.tab.setColour")).params).toEqual({ tabId: "tab-1", colour: "#1565C0" });
});

test("closing a tab asks first, then sends cmd.tab.close", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/cli/tab-1"));
  await window.getByRole("tab", { name: /Orchestrator/ }).press("Delete");
  await window.getByRole("button", { name: "Close", exact: true }).click();
  const call = await fakeHost.calls.waitFor("cmd.tab.close");
  expect(call.params).toEqual({ tabId: "tab-1" });
});
