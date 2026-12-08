// The Plans modal's cards and the phases view over fixture slices (M.ORCH-T3736). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { PhaseCard } from "../src/renderer/plans/PhasesView.tsx";
import { PlanCard } from "../src/renderer/plans/PlansModal.tsx";
import { phaseLine, roadmapLabel, statusKind, type PhaseRow, type PlanRow } from "../src/renderer/plans/plans.ts";

const plan: PlanRow = {
  key: "p1",
  title: "Electron parity",
  repo: "MindAttic.Orchestrator",
  status: "Draft",
  summary: "Every WPF panel in Electron.",
  path: "D:/Projects/MindAttic/MindAttic.Orchestrator/docs/plans/electron.md",
  where: "MindAttic.Orchestrator · 2 hours ago",
  accessibleName: "Plan: Electron parity",
};

const phase: PhaseRow = {
  repo: "MindAttic.Orchestrator",
  milestoneId: "M.ORCH-T3575",
  milestone: "Electron UI",
  checksPassed: 3,
  checksTotal: 5,
  fraction: 0.42,
  openTasks: 12,
  epics: [{ id: "M.ORCH-T3603", name: "Dashboard panels", level: "feature", status: "open", who: "ryan", fraction: 0.25 }],
};

void test("the Roadmap label carries its done share once read", () => {
  assert.equal(roadmapLabel(null), "Roadmap");
  assert.equal(roadmapLabel(0.424), "Roadmap (42%)");
});

void test("a phase's line counts its checks and open tasks", () => {
  assert.equal(phaseLine(phase), "3/5 checks · 12 open tasks");
  assert.equal(phaseLine({ ...phase, checksTotal: 0, openTasks: 1 }), "1 open task");
});

void test("ticket statuses map to badge kinds", () => {
  assert.equal(statusKind("closed"), "good");
  assert.equal(statusKind("open"), "neutral");
});

void test("a plan card shows its title, where, status and summary", () => {
  const html = renderToStaticMarkup(createElement(PlanCard, { row: plan }));
  for (const text of ["Electron parity", "MindAttic.Orchestrator · 2 hours ago", "Draft", "Every WPF panel in Electron.", "Show in folder"]) {
    assert.ok(html.includes(text), text);
  }
});

void test("a plan with no status or summary leaves those lines out", () => {
  const html = renderToStaticMarkup(createElement(PlanCard, { row: { ...plan, status: "", summary: "" } }));
  assert.ok(!html.includes("Status"));
});

void test("a phase card shows its milestone, share, line and epics", () => {
  const html = renderToStaticMarkup(createElement(PhaseCard, { phase }));
  for (const text of ["MindAttic.Orchestrator", "Electron UI", "42%", "3/5 checks · 12 open tasks", "Dashboard panels", "25%", "ryan"]) {
    assert.ok(html.includes(text), text);
  }
});
