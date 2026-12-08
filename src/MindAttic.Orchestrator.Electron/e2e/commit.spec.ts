// The Git menu's commit dialogs: pick, message, run, output (M.ORCH-T4107). Run only when the owner asks:
// npm run test:e2e, after npx mindattic-electron build.
import type { Page } from "@playwright/test";
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const project = (name: string) => ({ name, path: `D:/Projects/MindAttic/${name}`, notCloned: false });
const projects = { projects: [project("MindAttic.Orchestrator"), project("MindAttic.Tickets"), project("GTFO.EZ")], loaded: true, emptyReason: null };
const changes = [
  { ...project("MindAttic.Orchestrator"), changed: 0 },
  { ...project("MindAttic.Tickets"), changed: 0 },
  { ...project("GTFO.EZ"), changed: 2 },
];

test.use({
  appPath: ".",
  appName: "Orchestrator",
  fakeHostOptions: {
    state: { projects },
    methods: {
      "cmd.commit.start": (params: { all?: boolean }) => ({ kind: params.all ? "showCommitAll" : "showCommitProjects", target: "" }),
      "cmd.commit.changes": () => changes,
      "cmd.commit.run": () => ({ pushed: 1, nothingToDo: 0, failed: 0 }),
      "cmd.commit.all": () => 0,
    },
  },
});

const openFromGit = async (window: Page, item: string, title: string) => {
  await window.getByRole("menubar", { name: "Application menu" }).getByRole("menuitem", { name: "Git", exact: true }).click();
  await window.getByRole("menuitem", { name: item, exact: true }).click();
  return window.getByRole("dialog", { name: title });
};

test("The Git menu's items are live: enabled, none of them clicked", async ({ window }) => {
  await window.getByRole("menubar", { name: "Application menu" }).getByRole("menuitem", { name: "Git", exact: true }).click();
  for (const item of ["Commit and push projects…", "Refresh projects", "Commit + push all dirty projects…"])
    await expect(window.getByRole("menuitem", { name: item, exact: true })).toBeEnabled();
});

test("Commit and push projects commits the picked projects under the message and shows the totals", async ({ window, fakeHost }) => {
  const dialog = await openFromGit(window, "Commit and push projects…", "Commit and push projects");
  const tree = dialog.getByRole("tree", { name: "Projects" });
  await expect(tree.getByRole("treeitem", { name: /EZ {2}\(2 changed\)/ })).toBeVisible();
  await expect(dialog.getByRole("button", { name: "Commit and push", exact: true })).toBeDisabled();

  await dialog.getByRole("button", { name: "Pick changed" }).click();
  await dialog.getByRole("textbox", { name: "Commit message" }).fill("Tidy up");
  await dialog.getByRole("button", { name: "Commit and push 1 project" }).click();

  const call = await fakeHost.calls.waitFor("cmd.commit.run");
  expect(call.params).toEqual({ projects: ["GTFO.EZ"], message: "Tidy up" });
  await expect(dialog.getByTestId("commit-log")).toContainText("Committing and pushing 1 project(s)…");
  await expect(dialog.getByTestId("commit-log")).toContainText("Done: 1 pushed, 0 with nothing to do, 0 failed.");
});

test("Commit + push all runs under the default message when it is blank, then reads Close", async ({ window, fakeHost }) => {
  const dialog = await openFromGit(window, "Commit + push all dirty projects…", "Commit + push every dirty project");
  await dialog.getByRole("button", { name: "Commit + push all" }).click();

  const call = await fakeHost.calls.waitFor("cmd.commit.all");
  expect(call.params).toEqual({});
  await expect(dialog.getByTestId("commit-log")).toContainText("Done: every project committed and pushed, or had nothing to commit.");
  await dialog.getByRole("button", { name: "Close", exact: true }).last().click();
  await expect(dialog).toBeHidden();
});
