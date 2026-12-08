// The Plans modal and phases view in the built app over fixture slices (M.ORCH-T3736). Run only when the owner asks:
// npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const plans = {
  rows: [
    {
      key: "p1",
      title: "Electron parity",
      repo: "MindAttic.Orchestrator",
      status: "Draft",
      summary: "Every WPF panel in Electron.",
      path: "D:/plans/electron.md",
      where: "MindAttic.Orchestrator · 2 hours ago",
      accessibleName: "Plan: Electron parity",
    },
  ],
  isOpen: true,
  toolTip: "1 plan",
  title: "Plans (1)",
  emptyText: "No plans saved yet.",
  roadmapFraction: 0.42,
  roadmapLabel: "Roadmap (42%)",
};

const phases = {
  phases: [
    {
      repo: "MindAttic.Orchestrator",
      milestoneId: "M.ORCH-T3575",
      milestone: "Electron UI",
      checksPassed: 3,
      checksTotal: 5,
      fraction: 0.42,
      openTasks: 12,
      epics: [{ id: "M.ORCH-T3603", name: "Dashboard panels", level: "feature", status: "open", who: null, fraction: 0.25 }],
    },
  ],
  fraction: 0.42,
};

const instruction = (kind: string) => () => ({ kind, target: "" });

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: {
    state: { plans, phases },
    methods: {
      "cmd.plans.open": instruction("openFile"),
      "cmd.plans.reveal": instruction("revealFile"),
      "cmd.plans.close": () => true,
      "cmd.roadmap.show": instruction("openRoadmap"),
    },
  },
});

test("the Plans modal lists the plans and acts through cmd.plans.*", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/plans"));
  await expect(window.getByTestId("plans-modal")).toBeVisible();
  await window.getByRole("button", { name: "Open the plan: Electron parity" }).click();
  expect((await fakeHost.calls.waitFor("cmd.plans.open")).params).toEqual({ path: "D:/plans/electron.md" });
  await window.getByRole("button", { name: "Show in folder: Electron parity" }).click();
  expect((await fakeHost.calls.waitFor("cmd.plans.reveal")).params).toEqual({ path: "D:/plans/electron.md" });
  await window.getByRole("button", { name: "Close", exact: true }).click();
  await fakeHost.calls.waitFor("cmd.plans.close");
  await expect(window).toHaveURL(/#\/$/);
});

test("the phases view shows each repo's phase and the Roadmap entry opens the Roadmap", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/phases"));
  await expect(window.getByText("Electron UI")).toBeVisible();
  await expect(window.getByText("3/5 checks · 12 open tasks")).toBeVisible();
  await expect(window.getByTestId("phase-epic")).toHaveCount(1);
  await window.getByTestId("roadmap-entry").getByRole("button", { name: /Roadmap \(42%\)/ }).click();
  await fakeHost.calls.waitFor("cmd.roadmap.show");
});
