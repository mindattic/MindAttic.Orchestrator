// Live activity and host stats panels in the built app over fixture slices (M.ORCH-T3739). Run only when the owner asks:
// npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const activity = {
  rows: [
    { sessionId: "s1", repo: "MindAttic.Orchestrator", summary: "Reading the plans", startedUtc: new Date(Date.now() - 20 * 60_000).toISOString() },
    { sessionId: "s2", repo: "MindAttic.Tickets", summary: "Working", startedUtc: new Date().toISOString() },
  ],
};

const node = (machine: string, measuredUtc: string, used: number, cpu: number) => ({
  machine,
  measuredUtc,
  ageSeconds: 5,
  ramTotal: 64 * 1024 ** 3,
  ramFree: 16 * 1024 ** 3,
  cpuPercent: cpu,
  admissionLevel: "ok",
  admissionFits: 3,
  ramUsedPercent: used,
  ramFreeGb: 16,
  ramTotalGb: 64,
});

const hostStats = {
  drives: [{ root: "C:\\", freeGb: 16.454, usedPercent: 88 }],
  ramUsedPercent: 60,
  ramFreeGb: 25.6,
  memory: null,
  allocatePaused: true,
  diskHold: null,
  connectedMembers: ["someone@example.com"],
  nodes: [node("DESKTOP", "2026-12-08T00:00:00Z", 60, 20), node("LAPTOP", "2026-12-08T00:00:00Z", 40, 10)],
};

test.use({ appPath: ".", appName: "MindAttic.Orchestrator", fakeHostOptions: { state: { activity, hostStats } } });

test("live activity shows each ticket-less session and flags the overdue one", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/activity"));
  await expect(window.getByTestId("live-activity-row")).toHaveCount(2);
  await expect(window.getByText(/No ticket after 20m/)).toBeVisible();
  await window.getByRole("button", { name: "Jump to the CLI on MindAttic.Tickets" }).click();
  await expect(window).toHaveURL(/#\/code\/cli\/s2$/);
});

test("host stats shows the drives, RAM and every node's charts", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/hostStats"));
  await expect(window.getByText("16.45 GB (12%) free")).toBeVisible();
  await expect(window.getByText("25.6 GB (40%) Free")).toBeVisible();
  await expect(window.getByText("/allocate paused")).toBeVisible();
  await expect(window.getByTestId("host-node")).toHaveCount(2);
  fakeHost.setState("hostStats", { ...hostStats, nodes: [node("DESKTOP", "2026-12-08T00:00:05Z", 70, 90)] });
  await expect(window.getByTestId("host-node")).toHaveCount(1);
  await expect(window.getByTestId("host-node").getByText("90%")).toBeVisible();
});
