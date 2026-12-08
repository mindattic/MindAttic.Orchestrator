// The Tickets area's hierarchy map (M.ORCH-T3917) in the built app. Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const node = (id: string, parentId: string | null, level: string, over: object = {}) => ({
  id,
  repo: "Repo.A",
  parentId,
  title: `Title ${id}`,
  level,
  status: "open",
  approval: "approved",
  priority: 0,
  estimate: null,
  blocked: false,
  blockedBy: [],
  leaves: 1,
  leavesDone: 0,
  progress: 0,
  childCount: 0,
  expandable: false,
  working: null,
  ...over,
});

const ticketTree = {
  repos: [{ repo: "Repo.A", open: 4, leaves: 2, leavesDone: 1, progress: 0.5, roots: 1 }],
  nodes: [
    node("A-T1", null, "epic", { childCount: 1, expandable: true, leaves: 2 }),
    node("A-T2", "A-T1", "story", { childCount: 2, expandable: true, leaves: 2 }),
    node("A-T3", "A-T2", "task", { blocked: true, blockedBy: ["A-T4"] }),
    node("A-T4", "A-T2", "task", { status: "closed", leavesDone: 1 }),
  ],
  expanded: { "": ["Repo.A", "A-T1", "A-T2"] },
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: {
    state: { ticketTree },
    methods: { "cmd.tickets.expand": () => true, "cmd.tickets.collapse": () => true },
  },
});

test("the map draws the tree as nested boxes and zooms into one", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/tickets"));
  await window.getByRole("radio", { name: "Map" }).check();
  const map = window.getByRole("tree", { name: "Ticket hierarchy map" });
  for (const id of ["A-T1", "A-T2", "A-T3", "A-T4"])
    await expect(map.getByRole("treeitem", { name: new RegExp(`^${id} `) })).toBeVisible();
  await expect(map.locator('[data-tone="blocked"]')).toHaveCount(1);
  await map.getByRole("treeitem", { name: /^A-T3 / }).click();
  await expect(map.locator(".orch-ticket-map__arrow")).toHaveCount(1);
  await map.getByRole("treeitem", { name: /^A-T2 / }).click({ position: { x: 12, y: 6 } });
  await expect(map.getByRole("treeitem", { name: /^A-T1 / })).toHaveCount(0);
  await window.getByRole("button", { name: "All repos" }).click();
  await expect(map.getByRole("treeitem", { name: /^A-T1 / })).toBeVisible();
});
