// The Dashboard window (M.ORCH-T3749) in the built app. Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const ticket = {
  id: "M.ORCH-T1",
  repo: "MindAttic.Orchestrator",
  type: "feature",
  summary: "Login cards",
  priority: "+2",
  name: null,
  sessionId: null,
  assignee: null,
  waiting: null,
  status: "open",
};

const assigned = {
  people: [],
  logins: [
    {
      login: "someone@example.com",
      assigned: [ticket],
      unassigned: [],
      active: [],
      pending: [],
      closed: [],
      wontDo: [],
    },
  ],
};

const agents = { logins: [] };

const repos = {
  repos: [
    {
      name: "MindAttic.Orchestrator",
      path: "D:/Projects/MindAttic.Orchestrator",
      state: "working",
      openTickets: 3,
      tokensToday: 1200,
      tokensText: "1.2K",
      stateLabel: "Working",
      subtitle: "1 CLI",
      headline: "Working for 5m",
    },
  ],
  queue: [
    {
      id: "M.ORCH-T1",
      repo: "MindAttic.Orchestrator",
      rank: 1,
      isAssigned: false,
      isNext: true,
      reason: "Highest priority",
      status: "open",
    },
  ],
};

test.use({ appPath: ".", appName: "MindAttic.Orchestrator", fakeHostOptions: { state: { assigned, agents, repos } } });

test("the Dashboard window shows the repo tiles and queue, assigned work, and Audit off", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/dashboard"));
  const dashboard = window.getByTestId("dashboard-window");
  await expect(dashboard.getByText("1 repos · 1 working · 3 open")).toBeVisible();
  await expect(dashboard.getByTestId("repo-tile")).toHaveCount(1);
  await expect(dashboard.getByTestId("queue-row")).toHaveCount(1);
  await expect(dashboard.getByRole("tab", { name: "Audit" })).toHaveAttribute("aria-disabled", "true");
  await dashboard.getByRole("tab", { name: "Assigned work (1)" }).click();
  await expect(dashboard.getByTestId("assigned-view")).toBeVisible();
});

test("the Dashboard window command opens it", async ({ window }) => {
  await window.keyboard.press("Control+Shift+P");
  await window.getByRole("combobox").fill("Dashboard window");
  await window.keyboard.press("Enter");
  await expect.poll(async () => window.evaluate(() => location.hash)).toContain("panel/dashboard");
});
