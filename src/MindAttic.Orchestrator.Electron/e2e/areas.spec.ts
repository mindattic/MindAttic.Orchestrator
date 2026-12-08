// The Code, Tickets and Flow top-level tabs (M.ORCH-T3869) in the built app. Run only when the owner asks:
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

test("the three top tabs show, Code first and selected", async ({ window }) => {
  const strip = window.getByRole("tablist", { name: "Areas" });
  for (const name of ["Code", "Tickets", "Flow"]) await expect(strip.getByRole("tab", { name })).toBeVisible();
  await expect(strip.getByRole("tab", { name: "Code" })).toHaveAttribute("aria-selected", "true");
});

test("Ctrl+2 and Ctrl+3 open Tickets and Flow, and Ctrl+1 returns to the CLI Code last showed", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/cli/tab-1"));
  await expect(window.getByRole("group", { name: "MindAttic.Orchestrator" })).toBeVisible();
  await window.keyboard.press("Control+2");
  await expect(window).toHaveURL(/#\/tickets$/);
  await expect(window.getByText("The tickets tree isn't in the Electron app yet.")).toBeVisible();
  await window.keyboard.press("Control+3");
  await expect(window).toHaveURL(/#\/flow$/);
  await expect(window.getByText("The flow graph isn't in the Electron app yet.")).toBeVisible();
  await window.keyboard.press("Control+1");
  await expect(window).toHaveURL(/#\/code\/cli\/tab-1$/);
  await expect(window.getByRole("group", { name: "MindAttic.Orchestrator" })).toBeVisible();
});

test("the Code area stays mounted while another shows, so its CLI stays attached", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/cli/tab-1"));
  await expect(window.getByRole("group", { name: "MindAttic.Orchestrator" })).toBeVisible();
  await window.getByRole("tablist", { name: "Areas" }).getByRole("tab", { name: "Flow" }).click();
  await expect(window).toHaveURL(/#\/flow$/);
  const hidden = window.getByRole("group", { name: "MindAttic.Orchestrator", includeHidden: true });
  await expect(hidden).toHaveCount(1);
  await expect(hidden).toBeHidden();
});

test("a ticket's Tickets route opens the Tickets area on it", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/tickets/M.ORCH-T3869"));
  await expect(window.getByRole("tablist", { name: "Areas" }).getByRole("tab", { name: "Tickets" })).toHaveAttribute("aria-selected", "true");
  await expect(window.getByText("M.ORCH-T3869", { exact: true })).toBeVisible();
});
