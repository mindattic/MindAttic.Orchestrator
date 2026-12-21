// The New CLI dialog's login default, validation and cmd.cli.new payload (M.ORCH-T3741). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  defaultLogin,
  defaultPeerLogin,
  formProblem,
  newCliParams,
  peerFormProblem,
  peerMachines,
  resolveForm,
  type CliProvider,
  type LoginCard,
  type MeshMachine,
  type NewCliForm,
  type PeerLogin,
} from "../src/renderer/dialogs/newCli.ts";

const window = { used: null, resetAt: null, bar: 0, band: "low" as const };
const login = (email: string, more: Partial<LoginCard> = {}): LoginCard => ({
  email,
  displayName: email.split("@")[0] ?? email,
  color: null,
  signedIn: true,
  locked: false,
  off: false,
  fiveHour: window,
  weekly: window,
  billing: null,
  weeklyPace: { cutoffPercent: null, hold: null, limit: "none", linePercent: null, noFiveHourReading: false, noFiveHourWindow: false },
  org: null,
  apiSpend: null,
  teamCredit: null,
  ...more,
});

const apiKey = login("api-key@mindattic.vault", { displayName: "API key" });
const providers: CliProvider[] = [
  { key: "Claude", name: "Claude Code", models: ["claude-sonnet-5-5", "claude-opus-4-8"] },
  { key: "Codex", name: "OpenAI Codex", models: [] },
  { key: "Ollama", name: "Ollama", models: [] },
];
const form: NewCliForm = {
  login: "ryan@example.com",
  provider: "Claude",
  model: "",
  repo: "MindAttic.Orchestrator",
  kind: "terminal",
  elevated: false,
};

void test("the default login is never the API key, even when it's the only one or the one asked for", () => {
  assert.equal(defaultLogin([apiKey, login("ryan@example.com")]), "ryan@example.com");
  assert.equal(defaultLogin([apiKey]), "");
  assert.equal(defaultLogin([apiKey, login("ryan@example.com")], apiKey.email), "ryan@example.com");
});

void test("the default login skips one signed out or locked, and takes the preferred one when it can start", () => {
  const logins = [
    login("out@example.com", { signedIn: false }),
    login("locked@example.com", { locked: true }),
    login("a@example.com"),
    login("b@example.com"),
  ];
  assert.equal(defaultLogin(logins), "a@example.com");
  assert.equal(defaultLogin(logins, "B@example.com"), "b@example.com");
  assert.equal(defaultLogin(logins, "locked@example.com"), "a@example.com");
});

void test("Start waits for a usable login, a repo, and chat only on Claude", () => {
  const logins = [login("ryan@example.com"), login("locked@example.com", { locked: true })];
  assert.equal(formProblem(form, logins), undefined);
  assert.equal(formProblem(form, []), "No login is signed in on this machine.");
  assert.equal(formProblem({ ...form, login: "" }, logins), "Pick a login.");
  assert.equal(formProblem({ ...form, login: "locked@example.com" }, logins), "locked is locked.");
  assert.equal(formProblem({ ...form, repo: "  " }, logins), "Pick a repo, or type a folder's full path.");
  assert.equal(formProblem({ ...form, provider: "Ollama", kind: "chat" }, logins), "Only Claude, Codex, Gemini, Kimi open as chats.");
});

void test("the API key starts only when picked", () => {
  assert.equal(formProblem({ ...form, login: apiKey.email }, [apiKey]), undefined);
});

void test("unpicked fields resolve to the default login, Claude and its first model; chat falls back for a provider that can't open it", () => {
  const logins = [apiKey, login("ryan@example.com")];
  const picks = { repo: "MindAttic.Orchestrator", kind: "chat" as const, elevated: false };
  assert.deepEqual(resolveForm(picks, logins, providers), { ...form, kind: "chat", model: "claude-sonnet-5-5" });
  assert.deepEqual(resolveForm({ ...picks, provider: "Codex" }, logins, providers), { ...form, provider: "Codex", model: "", kind: "chat" });
  assert.deepEqual(resolveForm({ ...picks, provider: "Ollama" }, logins, providers), {
    ...form,
    provider: "Ollama",
    model: "",
    kind: "terminal",
  });
  assert.deepEqual(resolveForm({ ...picks, login: apiKey.email, model: "" }, logins, providers), {
    ...form,
    login: apiKey.email,
    kind: "chat",
  });
});

void test("the payload sends only what differs from the defaults, and always the kind", () => {
  assert.deepEqual(newCliParams({ ...form, repo: " MindAttic.Orchestrator " }), {
    login: "ryan@example.com",
    repo: "MindAttic.Orchestrator",
    provider: "Claude",
    kind: "terminal",
  });
  assert.deepEqual(newCliParams({ ...form, model: "claude-opus-4-8", kind: "chat", elevated: true, repo: "D:/Work" }), {
    login: "ryan@example.com",
    repo: "D:/Work",
    provider: "Claude",
    model: "claude-opus-4-8",
    kind: "chat",
    elevated: true,
  });
});

const peerLogin = (email: string, more: Partial<PeerLogin> = {}): PeerLogin => ({
  email,
  name: email.split("@")[0] ?? email,
  signedInThere: true,
  showBars: false,
  canAdd: true,
  addDimmed: false,
  locked: false,
  off: false,
  expanded: true,
  clis: [],
  statusWord: "",
  said: null,
  ...more,
});
const omni = {
  name: "Omni",
  nodeId: "omni",
  isThis: false,
  online: true,
  logins: [
    peerLogin("api-key@mindattic.vault"),
    peerLogin("out@example.com", { signedInThere: false }),
    peerLogin("jo@example.com"),
  ],
} as unknown as MeshMachine;

void test("another machine: only online peers, a login signed in there and never the API key, sent as machine (M.ORCH-T4038)", () => {
  const here = { ...omni, nodeId: "here", isThis: true } as MeshMachine;
  const offline = { ...omni, nodeId: "off", online: false } as MeshMachine;
  assert.deepEqual(peerMachines([here, omni, offline]), [omni]);
  assert.equal(defaultPeerLogin(omni), "jo@example.com");
  assert.equal(defaultPeerLogin(omni, "out@example.com"), "jo@example.com");
  const peerForm: NewCliForm = { ...form, login: "jo@example.com", machine: "omni" };
  assert.equal(peerFormProblem(peerForm, omni), undefined);
  assert.equal(peerFormProblem({ ...peerForm, login: "out@example.com" }, omni), "out isn't signed in on Omni.");
  assert.equal(peerFormProblem({ ...peerForm, kind: "chat" }, omni), "A chat opens on this machine only.");
  assert.equal(newCliParams(peerForm).machine, "omni");
  assert.equal(newCliParams(form).machine, undefined);
});
