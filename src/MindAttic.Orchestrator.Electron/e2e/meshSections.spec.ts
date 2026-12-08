// Other mesh nodes' sections in the sidebar (M.ORCH-T3724): their logins, CLIs, presence marks, Stop and + Add. Run only when
// the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const login = (email: string, name: string, clis: object[], over: object = {}) => ({
  email,
  name,
  signedInThere: true,
  showBars: true,
  canAdd: true,
  addDimmed: false,
  locked: false,
  off: false,
  expanded: true,
  clis,
  statusWord: "",
  said: null,
  ...over,
});

const machine = (name: string, nodeId: string, isThis: boolean, logins: object[]) => ({
  name,
  nodeId,
  isThis,
  online: true,
  logins,
  problem: null,
  note: null,
  colour: "#4FC3F7",
  expanded: true,
  mirror: null,
});

const sidebar = {
  machines: [
    machine("PC1", "pc1", true, [
      login("someone@example.com", "Someone", [
        { tabId: "tab-1", title: "Here CLI", status: "busy", kind: "terminal" },
      ]),
    ]),
    machine("PC2", "pc2", false, [
      login(
        "someone@example.com",
        "Someone",
        [{ tabId: "pc2/s1", title: "Peer CLI", status: "asking", kind: "terminal" }],
        { said: "Started MindAttic.Web" },
      ),
      login("locked@example.com", "Locked", [], {
        canAdd: false,
        addDimmed: true,
        locked: true,
        statusWord: "Locked on PC2",
      }),
    ]),
  ],
};
const presence = { viewers: { "tab-1": [{ machine: "pc2", name: "PC2", colour: "#FF8800" }] } };
const tile = (name: string) => ({
  name,
  path: `D:/Projects/MindAttic/${name}`,
  state: "dormant",
  openTickets: 0,
  tokensToday: 0,
  tokensText: "",
  stateLabel: "",
  subtitle: "",
  headline: "",
});
const repos = { repos: [tile("MindAttic.Web")], queue: [] };

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: {
    state: { sidebar, presence, repos },
    methods: { "cmd.mesh.stopOnPeer": () => true, "cmd.mesh.startOnPeer": () => true },
  },
});

test("another node is its own section with its logins, CLIs and last answer", async ({ window }) => {
  const tree = window.getByRole("tree", { name: "Machines, logins and CLIs" });
  await expect(tree.getByText("PC2", { exact: true })).toBeVisible();
  await expect(tree.getByText("Peer CLI", { exact: true })).toBeVisible();
  await expect(tree.getByText("Started MindAttic.Web", { exact: true })).toBeVisible();
  await expect(tree.getByText("Locked", { exact: true })).toBeVisible();
});

test("a CLI shows the other nodes that have it on screen", async ({ window }) => {
  await expect(window.getByRole("treeitem", { name: /Here CLI/ }).getByTitle("PC2")).toBeVisible();
});

test("a peer CLI's Stop confirms and sends cmd.mesh.stopOnPeer", async ({ window, fakeHost }) => {
  await window.getByRole("button", { name: "Stop Peer CLI on PC2" }).click();
  await window.getByRole("dialog", { name: "Stop CLI" }).getByRole("button", { name: "Stop" }).click();
  const call = await fakeHost.calls.waitFor("cmd.mesh.stopOnPeer");
  expect(call.params).toEqual({ gateway: "pc2", sessionId: "s1" });
});

test("a peer's + Add starts the ticked repo there through cmd.mesh.startOnPeer", async ({ window, fakeHost }) => {
  const adds = window.getByRole("treeitem", { name: "Add" });
  await expect(adds.nth(2)).toHaveAttribute("aria-disabled", "true");
  await adds.nth(1).click();
  const dialog = window.getByRole("dialog", { name: "Start on PC2" });
  await dialog
    .getByRole("tree", { name: "Projects" })
    .getByRole("treeitem", { name: /Web/ })
    .getByRole("checkbox")
    .check();
  await dialog.getByRole("button", { name: "Add" }).click();
  const call = await fakeHost.calls.waitFor("cmd.mesh.startOnPeer");
  expect(call.params).toEqual({ machine: "pc2", login: "someone@example.com", repo: "MindAttic.Web" });
});
