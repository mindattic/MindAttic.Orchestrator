// A worked leaf jumps to its CLI (M.ORCH-T3923). Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const sidebar = {
  machines: [
    {
      name: "PC1",
      nodeId: "pc1",
      isThis: true,
      online: true,
      logins: [
        {
          email: "a@example.com",
          name: "A",
          signedInThere: true,
          showBars: false,
          canAdd: true,
          addDimmed: false,
          locked: false,
          off: false,
          expanded: true,
          clis: [{ tabId: "s-here", title: "Repo.A CLI", status: "busy", kind: "terminal" }],
          statusWord: "",
          said: null,
        },
      ],
      problem: null,
      note: null,
      colour: null,
      expanded: true,
      mirror: null,
    },
  ],
};

const leaf = {
  id: "A-T3",
  repo: "Repo.A",
  parentId: null,
  title: "Title A-T3",
  level: "task",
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
  working: { login: "a@example.com", session: "s-here", node: "pc1" },
};

const ticketTree = {
  repos: [{ repo: "Repo.A", open: 1, leaves: 1, leavesDone: 0, progress: 0, roots: 1 }],
  nodes: [leaf],
  expanded: { "": ["Repo.A"] },
};

test.use({ appPath: ".", appName: "MindAttic.Orchestrator", fakeHostOptions: { state: { sidebar, ticketTree } } });

test("a worked leaf shows its CLI and node, and a click opens that CLI in Code", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/tickets"));
  const badge = window.getByRole("button", { name: /Repo\.A CLI/ });
  await expect(badge).toContainText("PC1");
  await badge.click();
  await expect(window).toHaveURL(/#\/code\/cli\/s-here$/);
});
