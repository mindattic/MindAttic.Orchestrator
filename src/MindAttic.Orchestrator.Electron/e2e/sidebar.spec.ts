// The sidebar tree in the built app (M.ORCH-T3722). Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const login = (email: string, name: string, clis: object[], canAdd = true) => ({
  email,
  name,
  signedInThere: true,
  showBars: true,
  canAdd,
  addDimmed: !canAdd,
  locked: false,
  off: false,
  expanded: true,
  clis,
  statusWord: "",
  said: null,
});

const sidebar = {
  machines: [
    {
      name: "PC1",
      nodeId: "pc1",
      isThis: true,
      online: true,
      logins: [
        login("someone@example.com", "Someone", [{ tabId: "tab-1", title: "MindAttic.Orchestrator", status: "busy", kind: "terminal" }]),
        login("other@example.com", "Other", [], false),
      ],
      problem: null,
      note: null,
      colour: "#4FC3F7",
      expanded: true,
      mirror: null,
    },
  ],
};

test.use({ appPath: ".", appName: "MindAttic.Orchestrator", fakeHostOptions: { state: { sidebar } } });

test("the tree shows machines, logins and CLIs", async ({ window }) => {
  const tree = window.getByRole("tree", { name: "Machines, logins and CLIs" });
  await expect(tree.getByText("PC1", { exact: true })).toBeVisible();
  await expect(tree.getByText("Someone", { exact: true })).toBeVisible();
  await expect(tree.getByText("MindAttic.Orchestrator", { exact: true })).toBeVisible();
  await expect(tree.getByText("General Prompt", { exact: true })).toBeVisible();
});

test("+ Add is disabled where the login can't add", async ({ window }) => {
  const adds = window.getByRole("treeitem", { name: "Add" });
  await expect(adds.nth(0)).not.toHaveAttribute("aria-disabled", "true");
  await expect(adds.nth(1)).toHaveAttribute("aria-disabled", "true");
});

test("a chevron sends cmd.sidebar.setExpanded", async ({ window, fakeHost }) => {
  await window.getByRole("treeitem", { name: "Someone" }).click();
  const call = await fakeHost.calls.waitFor("cmd.sidebar.setExpanded");
  expect(call.params).toEqual({ machine: "pc1", login: "someone@example.com", expanded: false });
});

test("selecting a CLI opens its route", async ({ window }) => {
  await window.getByRole("treeitem", { name: "MindAttic.Orchestrator" }).click();
  await expect(window).toHaveURL(/#\/cli\/tab-1$/);
});
