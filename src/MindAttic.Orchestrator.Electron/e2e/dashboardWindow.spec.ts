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

const audit = {
  ranUtc: "2026-12-08T10:00:00Z",
  tookMs: 2500,
  reposScanned: 12,
  filesScanned: 3400,
  running: false,
  error: null,
  drift: [
    {
      file: "AGENTS.md",
      repo: "MindAttic.Orchestrator",
      path: "D:/Projects/MindAttic.Orchestrator/AGENTS.md",
      canonicalPath: "D:/Projects/MindAttic.Tickets/AGENTS.md",
      canonicalCount: 9,
      total: 12,
      variants: 3,
      similarity: 0.87,
      custom: false,
    },
  ],
  missing: [
    {
      file: "run.ps1",
      repo: "MindAttic.Vault",
      haveIt: 10,
      eligible: 12,
      examplePath: "D:/Projects/MindAttic.Orchestrator/run.ps1",
    },
  ],
  duplicates: [
    {
      files: [
        { repo: "MindAttic.Orchestrator", path: "src/Paths.cs", lines: 80 },
        { repo: "MindAttic.Tickets", path: "src/Paths.cs", lines: 80 },
      ],
      identical: true,
      similarity: 1,
      sharedLines: 80,
      suggestedHome: "MindAttic.Helpers",
      widespread: false,
      repoCount: 2,
    },
  ],
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: { state: { assigned, agents, repos, audit }, methods: { "cmd.audit.run": () => true } },
});

test("the Dashboard window shows the repo tiles and queue and assigned work", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/dashboard"));
  const dashboard = window.getByTestId("dashboard-window");
  await expect(dashboard.getByText("1 repos · 1 working · 3 open")).toBeVisible();
  await expect(dashboard.getByTestId("repo-tile")).toHaveCount(1);
  await expect(dashboard.getByTestId("queue-row")).toHaveCount(1);
  await dashboard.getByRole("tab", { name: "Assigned work (1)" }).click();
  await expect(dashboard.getByTestId("assigned-view")).toBeVisible();
});

test("the Audit tab lists drift, missing files and duplicates, and Run audit sends cmd.audit.run", async ({
  window,
  fakeHost,
}) => {
  await window.evaluate(() => (location.hash = "#/code/panel/dashboard"));
  const dashboard = window.getByTestId("dashboard-window");
  await dashboard.getByRole("tab", { name: "Audit (3)" }).click();
  await expect(dashboard.getByTestId("audit-drift")).toHaveCount(1);
  await expect(dashboard.getByTestId("audit-missing")).toHaveCount(1);
  await expect(dashboard.getByTestId("audit-duplicate")).toHaveCount(1);
  await expect(dashboard.getByTestId("audit-error")).toHaveCount(0);
  await dashboard.getByTestId("audit-run").click();
  expect((await fakeHost.calls.waitFor("cmd.audit.run")).params).toEqual({});
  fakeHost.setState("audit", { ...audit, running: true, error: "The report couldn't be saved." });
  await expect(dashboard.getByTestId("audit-run")).toBeDisabled();
  await expect(dashboard.getByTestId("audit-error")).toContainText("The report couldn't be saved.");
});

test("the Dashboard window command opens it", async ({ window }) => {
  await window.keyboard.press("Control+Shift+P");
  await window.getByRole("combobox").fill("Dashboard window");
  await window.keyboard.press("Enter");
  await expect.poll(async () => window.evaluate(() => location.hash)).toContain("panel/dashboard");
});
