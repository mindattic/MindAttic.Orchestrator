// The Dashboard window's tabs, headline and opening (M.ORCH-T3749). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  AUDIT_PENDING,
  dashboardHeadline,
  dashboardRoute,
  dashboardTabs,
  openDashboardWindow,
} from "../src/renderer/dashboard/dashboardTabs.ts";
import type { AssignedSlice, ReposSlice, WorkTicket } from "../src/renderer/work/work.ts";

const tile = (
  name: string,
  state: "dormant" | "waiting" | "working",
  openTickets: number,
): ReposSlice["repos"][number] => ({
  name,
  path: `D:/Projects/${name}`,
  state,
  openTickets,
  tokensToday: 0,
  tokensText: "",
  stateLabel: state,
  subtitle: "",
  headline: "",
});

const repos: ReposSlice = {
  repos: [tile("Repo.A", "working", 3), tile("Repo.B", "dormant", 2), tile("Repo.C", "waiting", 0)],
  queue: [
    { id: "A-T1", repo: "Repo.A", rank: 1, isAssigned: false, isNext: true, reason: "", status: "open" },
    { id: "B-T1", repo: "Repo.B", rank: 2, isAssigned: true, isNext: false, reason: "", status: "open" },
  ],
};

const ticket: WorkTicket = {
  id: "A-T1",
  repo: "Repo.A",
  type: "feature",
  summary: "One",
  priority: "+1",
  name: null,
  sessionId: null,
  assignee: null,
  waiting: null,
  status: "open",
};

const assigned: AssignedSlice = {
  people: [],
  logins: [
    {
      login: "a@example.com",
      assigned: [ticket, ticket],
      unassigned: [],
      active: [],
      pending: [],
      closed: [],
      wontDo: [],
    },
    { login: "b@example.com", assigned: [ticket], unassigned: [], active: [], pending: [], closed: [], wontDo: [] },
  ],
};

void test("the tabs count the queue and the assigned work, and Audit is off with its reason", () => {
  assert.deepEqual(dashboardTabs(repos, assigned), [
    { key: "repos", label: "Repos (2)" },
    { key: "assigned", label: "Assigned work (3)" },
    { key: "agents", label: "Agents" },
    { key: "audit", label: "Audit", disabled: AUDIT_PENDING },
  ]);
  assert.deepEqual(
    dashboardTabs(undefined, undefined).map((tab) => tab.label),
    ["Repos", "Assigned work", "Agents", "Audit"],
  );
});

void test("the headline counts repos, the working ones and the open tickets", () => {
  assert.equal(dashboardHeadline(repos), "3 repos · 1 working · 5 open");
  assert.equal(dashboardHeadline({ repos: [], queue: [] }), "0 repos");
  assert.equal(dashboardHeadline(undefined), "Connecting to the backend...");
});

void test("the command opens its own window, else the panel here", async () => {
  const here: string[] = [];
  const windows: string[] = [];
  await openDashboardWindow(
    (route) => here.push(route),
    (route) => {
      windows.push(route);
      return Promise.resolve();
    },
  );
  assert.deepEqual(windows, [dashboardRoute()]);
  assert.equal(here.length, 0);
  await openDashboardWindow((route) => here.push(route));
  await openDashboardWindow(
    (route) => here.push(route),
    () => Promise.reject(new Error("no windows")),
  );
  assert.deepEqual(here, [dashboardRoute(), dashboardRoute()]);
  assert.equal(dashboardRoute(), "/code/panel/dashboard");
});
