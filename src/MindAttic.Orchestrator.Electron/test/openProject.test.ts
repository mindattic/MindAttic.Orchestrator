// Open Project and Discover Projects' list, filter and open params (M.ORCH-T3742). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { TreeNode } from "@mindattic/electron-react";
import type { LoginCard, RepoTile } from "../src/renderer/dialogs/newCli.ts";
import {
  discoverAddLabel,
  discoverHeader,
  emptyText,
  filterRepos,
  generalPromptKey,
  groupKeys,
  openProblem,
  openProjectHint,
  openProjectCalls,
  openProjectNodes,
  pickedRepos,
  projectMenu,
  projectTip,
} from "../src/renderer/dialogs/openProject.ts";

const repo = (name: string): RepoTile => ({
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
const repos = [repo("MindAttic.Orchestrator"), repo("MindAttic.Tickets"), repo("GTFO.EZ")];
const window5 = { used: 0, resetAt: null, bar: 0, band: "low" as const };
const login = (over: Partial<LoginCard> = {}): LoginCard => ({
  email: "ryan@example.com",
  displayName: "Ryan",
  color: null,
  signedIn: true,
  locked: false,
  off: false,
  fiveHour: window5,
  weekly: window5,
  billing: null,
  org: null,
  ...over,
});

void test("the filter narrows by name from 3 characters, any case", () => {
  assert.equal(filterRepos(repos, "ti").length, 3);
  assert.deepEqual(
    filterRepos(repos, " TICK ").map((r) => r.name),
    ["MindAttic.Tickets"],
  );
  assert.deepEqual(filterRepos(repos, "nothing"), []);
});

void test("the tree is General Prompt, a divider, then the projects; every group opens", () => {
  const projects: TreeNode<RepoTile>[] = [
    {
      key: "MindAttic",
      label: "MindAttic",
      children: [{ key: "MindAttic.Tickets", label: "Tickets", data: repos[1] }],
    },
  ];
  const nodes = openProjectNodes(projects);
  const [first] = nodes;
  assert.ok(first);
  assert.equal(first.key, generalPromptKey);
  assert.equal(first.disabled, undefined);
  assert.equal(nodes[1]?.divider, true);
  assert.equal(nodes[2], projects[0]);
  assert.deepEqual([...groupKeys(nodes)], ["MindAttic"]);
});

void test("picks keep the roster's order and survive the filter", () => {
  const checked = new Set(["GTFO.EZ", "MindAttic.Orchestrator"]);
  assert.deepEqual(
    pickedRepos(repos, checked).map((r) => r.name),
    ["MindAttic.Orchestrator", "GTFO.EZ"],
  );
});

void test("the General Prompt and each project open on the login through cmd.project.open", () => {
  assert.deepEqual(openProjectCalls("ryan@example.com", [repo("MindAttic.Orchestrator")], true), [
    { login: "ryan@example.com", kind: "Claude" },
    { login: "ryan@example.com", repo: "MindAttic.Orchestrator", kind: "Claude" },
  ]);
  assert.deepEqual(openProjectCalls("ryan@example.com", [repo("A")], false, "Codex"), [{ login: "ryan@example.com", repo: "A", kind: "Codex" }]);
  assert.deepEqual(openProjectCalls("ryan@example.com", [], false), []);
});

void test("a project not cloned here says so in its tip", () => {
  assert.equal(projectTip({ name: "GTFO.EZ", path: "D:/Projects/MindAttic/GTFO.EZ", notCloned: false }), "D:/Projects/MindAttic/GTFO.EZ");
  assert.equal(
    projectTip({ name: "GTFO.EZ", path: "D:/Projects/MindAttic/GTFO.EZ", notCloned: true }),
    "D:/Projects/MindAttic/GTFO.EZ (not on this machine yet)",
  );
});

void test("a cloned project's leaf row has a Commit… entry, and no other row has a menu", () => {
  const cloned = { name: "GTFO.EZ", path: "D:/Projects/MindAttic/GTFO.EZ", notCloned: false };
  assert.deepEqual(projectMenu(cloned, true), [{ id: "commit", label: "Commit…" }]);
  assert.deepEqual(projectMenu(cloned, false), []);
  assert.deepEqual(projectMenu({ ...cloned, notCloned: true }, true), []);
  assert.deepEqual(projectMenu(undefined, true), []);
});

void test("only a signed-in, unlocked login opens one", () => {
  assert.equal(openProblem(login()), undefined);
  assert.match(openProblem(login({ signedIn: false })) ?? "", /signed in/);
  assert.match(openProblem(login({ locked: true })) ?? "", /locked/);
  assert.match(openProblem(undefined) ?? "", /No login/);
});

void test("the window's words", () => {
  assert.equal(openProjectHint("Ryan"), "Tick what to open for Ryan, then Add.");
  assert.equal(openProjectHint(), "Tick what to open for this login, then Add.");
  assert.equal(emptyText(0), "No repos are known yet.");
  assert.equal(emptyText(3), "No repo matches that filter");
  assert.equal(emptyText(0, "No GitHub token in Vault."), "No GitHub token in Vault.");
  assert.equal(emptyText(0, null, false), "Reading the project roster…");
  assert.equal(discoverHeader(1), "1 git repo under the workspace root aren't on the roster yet. Pick which to add.");
  assert.equal(discoverAddLabel(0), "Add");
  assert.equal(discoverAddLabel(1), "Add 1 project");
  assert.equal(discoverAddLabel(4), "Add 4 projects");
});
