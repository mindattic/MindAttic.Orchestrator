// The Dashboard window's tabs, headline, audit and opening (M.ORCH-T3749, M.ORCH-T4118). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  auditFindings,
  auditSummary,
  driftNote,
  duplicateNote,
  missingNote,
  type AuditSlice,
} from "../src/renderer/dashboard/audit.ts";
import {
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

const audit: AuditSlice = {
  ranUtc: "2026-12-08T10:00:00Z",
  tookMs: 2500,
  reposScanned: 12,
  filesScanned: 3400,
  running: false,
  error: null,
  drift: [
    {
      file: "AGENTS.md",
      repo: "Repo.A",
      path: "D:/Projects/Repo.A/AGENTS.md",
      canonicalPath: "D:/Projects/Repo.B/AGENTS.md",
      canonicalCount: 9,
      total: 12,
      variants: 3,
      similarity: 0.874,
      custom: false,
    },
  ],
  missing: [
    { file: "run.ps1", repo: "Repo.C", haveIt: 10, eligible: 12, examplePath: "D:/Projects/Repo.A/run.ps1" },
    { file: "version.ps1", repo: "Repo.C", haveIt: 4, eligible: 12, examplePath: "D:/Projects/Repo.A/version.ps1" },
  ],
  duplicates: [
    {
      files: [
        { repo: "Repo.A", path: "src/Paths.cs", lines: 80 },
        { repo: "Repo.B", path: "src/Paths.cs", lines: 80 },
      ],
      identical: true,
      similarity: 1,
      sharedLines: 80,
      suggestedHome: "MindAttic.Helpers",
      widespread: false,
      repoCount: 2,
    },
    {
      files: [
        { repo: "Repo.A", path: "src/Retry.cs", lines: 40 },
        { repo: "Repo.C", path: "src/Retry.cs", lines: 44 },
      ],
      identical: false,
      similarity: 0.9,
      sharedLines: 36,
      suggestedHome: "",
      widespread: true,
      repoCount: 2,
    },
  ],
};

void test("the tabs count the queue, the assigned work and the audit's findings", () => {
  assert.deepEqual(dashboardTabs(repos, assigned, audit), [
    { key: "repos", label: "Repos (2)" },
    { key: "assigned", label: "Assigned work (3)" },
    { key: "agents", label: "Agents" },
    { key: "audit", label: "Audit (5)" },
  ]);
  assert.deepEqual(
    dashboardTabs(undefined, undefined).map((tab) => tab.label),
    ["Repos", "Assigned work", "Agents", "Audit"],
  );
});

void test("the audit's findings, summary and notes read from the slice", () => {
  assert.equal(auditFindings(audit), 5);
  assert.equal(auditFindings(undefined), 0);
  const summary = auditSummary(audit);
  assert.ok(summary.startsWith("Ran "));
  assert.ok(summary.endsWith(" · 12 repos · 3,400 files · took 2.5s"));
  assert.ok(auditSummary({ ...audit, running: true }).startsWith("Running; the findings are the last run's · Ran "));
  assert.equal(auditSummary({ ...audit, ranUtc: null }), "No audit has run yet.");
  assert.equal(auditSummary({ ...audit, ranUtc: null, running: true }), "Running the first audit...");
  assert.deepEqual(audit.drift.map(driftNote), ["87% like the copy 9 of 12 repos hold"]);
  assert.deepEqual(audit.missing.map(missingNote), ["10 of 12 repos have it", "4 of 12 repos have it"]);
  assert.deepEqual(audit.duplicates.map(duplicateNote), [
    "identical · 80 shared lines · 2 repos · home: MindAttic.Helpers",
    "90% alike · 36 shared lines · 2 repos",
  ]);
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
