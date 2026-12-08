// The Assigned work, Agents and Repos panels in the built app (M.ORCH-T3737). Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const ticket = { id: "M.ORCH-T1", repo: "MindAttic.Orchestrator", type: "feature", summary: "Login cards", priority: "+2", name: null, sessionId: null, assignee: null, waiting: null, status: "open" };

const assigned = {
  people: [{ email: "someone@example.com", name: "Someone", trailing: "", outOfRoom: null, room: "hasRoom", roomLabel: "Has room" }],
  logins: [{ login: "someone@example.com", assigned: [ticket], unassigned: [], active: [], pending: [], closed: [], wontDo: [] }],
};

const agents = {
  logins: [{ login: "someone@example.com", agents: [{ id: "agt-1", role: "implementer", state: "running", unit: "", heartbeat: "now", isRunning: true, line: "Working M.ORCH-T1", tip: "", key: "agt-1" }] }],
};

const repos = {
  repos: [{ name: "MindAttic.Orchestrator", path: "D:\\Projects\\MindAttic.Orchestrator", state: "working", openTickets: 3, tokensToday: 1200, tokensText: "1.2K", stateLabel: "Working", subtitle: "1 CLI", headline: "Working for 5m" }],
  queue: [{ id: "M.ORCH-T1", repo: "MindAttic.Orchestrator", rank: 1, isAssigned: false, isNext: true, reason: "Highest priority", status: "open" }],
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: {
    state: { assigned, agents, repos },
    methods: { "cmd.queue.start": () => ({ ok: true, message: "Started M.ORCH-T1 in MindAttic.Orchestrator." }) },
  },
});

test("Assigned work lists a login's tickets by tab", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/assigned"));
  await expect(window.getByRole("tab", { name: "Assigned (1)" })).toBeVisible();
  await expect(window.getByTestId("work-ticket")).toContainText("+2 · feature · Login cards");
});

test("Agents lists each login's agents", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/agents"));
  await expect(window.getByTestId("agent-row")).toContainText("Working M.ORCH-T1");
});

test("Repos shows the tiles and the queue, an id opening Tickets", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/repos"));
  await expect(window.getByTestId("repo-tile")).toContainText("MindAttic.Orchestrator");
  await window.getByTestId("queue-row").getByRole("button", { name: "M.ORCH-T1" }).click();
  await expect(window).toHaveURL(/#\/tickets\/M\.ORCH-T1$/);
});

test("a queue row's Start sends cmd.queue.start and says what happened; Release waits for a claim", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/repos"));
  const row = window.getByTestId("queue-row");
  await expect(row.getByRole("button", { name: "Release" })).toBeDisabled();
  await row.getByRole("button", { name: "Start" }).click();
  expect((await fakeHost.calls.waitFor("cmd.queue.start")).params).toEqual({ id: "M.ORCH-T1" });
  await expect(window.getByRole("status").filter({ hasText: "Started M.ORCH-T1" })).toBeVisible();
});
