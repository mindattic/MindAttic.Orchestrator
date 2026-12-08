// The Tickets area's hierarchy tree (M.ORCH-T3903) in the built app. Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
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
  repos: [
    { repo: "Repo.A", open: 3, leaves: 1, leavesDone: 0, progress: 0, roots: 1 },
    { repo: "Repo.B", open: 1, leaves: 1, leavesDone: 0, progress: 0, roots: 1 },
  ],
  nodes: [
    node("A-T1", null, "epic", { childCount: 1, expandable: true }),
    node("A-T2", "A-T1", "story", { childCount: 1, expandable: true }),
    node("A-T3", "A-T2", "task", { blocked: true, blockedBy: ["A-T9"] }),
  ],
  expanded: { "": ["Repo.A", "A-T1", "A-T2"] },
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: { state: { ticketTree }, methods: { "cmd.tickets.expand": () => true, "cmd.tickets.collapse": () => true, "cmd.tickets.reveal": () => null } },
});

test("rows show each level with its id, status and state", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/tickets"));
  const tree = window.getByRole("tree", { name: "Ticket hierarchy" });
  await expect(tree.getByText("Repo.A", { exact: true })).toBeVisible();
  for (const id of ["A-T1", "A-T2", "A-T3"]) await expect(tree.getByText(id, { exact: true })).toBeVisible();
  await expect(tree.getByText("blocked", { exact: true })).toBeVisible();
  await expect(tree.getByRole("progressbar", { name: "A-T1 progress" })).toBeVisible();
});

test("a chevron on a collapsed repo sends cmd.tickets.expand", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/tickets"));
  const repo = window.getByRole("treeitem", { name: "Repo.B" });
  await repo.focus();
  await window.keyboard.press("ArrowRight");
  const call = await fakeHost.calls.waitFor("cmd.tickets.expand");
  expect(call.params).toEqual({ id: "Repo.B" });
});

test("the level filter hides tickets of other levels", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/tickets"));
  await window.getByRole("combobox", { name: "Level" }).click();
  await window.getByRole("option", { name: "epic" }).click();
  const tree = window.getByRole("tree", { name: "Ticket hierarchy" });
  await expect(tree.getByText("A-T1", { exact: true })).toBeVisible();
  await expect(tree.getByText("A-T3", { exact: true })).toHaveCount(0);
});

test("tickets/{id} selects that ticket", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/tickets/A-T3"));
  await expect(window.getByRole("treeitem", { name: /A-T3/ })).toHaveAttribute("aria-selected", "true");
});

test("tickets/{id} not loaded asks Core to reveal it, and says when there's no such ticket", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/tickets/Z-T99"));
  const call = await fakeHost.calls.waitFor("cmd.tickets.reveal");
  expect(call.params).toEqual({ id: "Z-T99" });
  await expect(window.getByText("There's no ticket Z-T99.")).toBeVisible();
});
