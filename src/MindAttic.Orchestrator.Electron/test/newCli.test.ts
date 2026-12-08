// The New CLI dialog's login default, validation and cmd.cli.new payload (M.ORCH-T3741). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { defaultLogin, formProblem, newCliParams, resolveForm, type CliProvider, type LoginCard, type NewCliForm } from "../src/renderer/dialogs/newCli.ts";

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
  org: null,
  ...more,
});

const apiKey = login("api-key@mindattic.vault", { displayName: "API key" });
const providers: CliProvider[] = [
  { key: "Claude", name: "Claude Code", models: ["claude-sonnet-5-5", "claude-opus-4-8"] },
  { key: "Codex", name: "OpenAI Codex", models: [] },
];
const form: NewCliForm = { login: "ryan@example.com", provider: "Claude", model: "", repo: "MindAttic.Orchestrator", kind: "terminal", elevated: false };

void test("the default login is never the API key, even when it's the only one or the one asked for", () => {
  assert.equal(defaultLogin([apiKey, login("ryan@example.com")]), "ryan@example.com");
  assert.equal(defaultLogin([apiKey]), "");
  assert.equal(defaultLogin([apiKey, login("ryan@example.com")], apiKey.email), "ryan@example.com");
});

void test("the default login skips one signed out or locked, and takes the preferred one when it can start", () => {
  const logins = [login("out@example.com", { signedIn: false }), login("locked@example.com", { locked: true }), login("a@example.com"), login("b@example.com")];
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
  assert.equal(formProblem({ ...form, provider: "Codex", kind: "chat" }, logins), "Only Claude opens as a chat.");
});

void test("the API key starts only when picked", () => {
  assert.equal(formProblem({ ...form, login: apiKey.email }, [apiKey]), undefined);
});

void test("unpicked fields resolve to the default login, Claude and its first model; chat falls back for a provider that can't open it", () => {
  const logins = [apiKey, login("ryan@example.com")];
  const picks = { repo: "MindAttic.Orchestrator", kind: "chat" as const, elevated: false };
  assert.deepEqual(resolveForm(picks, logins, providers), { ...form, kind: "chat", model: "claude-sonnet-5-5" });
  assert.deepEqual(resolveForm({ ...picks, provider: "Codex" }, logins, providers), { ...form, provider: "Codex", model: "", kind: "terminal" });
  assert.deepEqual(resolveForm({ ...picks, login: apiKey.email, model: "" }, logins, providers), { ...form, login: apiKey.email, kind: "chat" });
});

void test("the payload sends only what differs from the defaults", () => {
  assert.deepEqual(newCliParams({ ...form, repo: " MindAttic.Orchestrator " }), { login: "ryan@example.com", repo: "MindAttic.Orchestrator", provider: "Claude" });
  assert.deepEqual(newCliParams({ ...form, model: "claude-opus-4-8", kind: "chat", elevated: true, repo: "D:/Work" }), {
    login: "ryan@example.com",
    repo: "D:/Work",
    provider: "Claude",
    model: "claude-opus-4-8",
    kind: "chat",
    elevated: true,
  });
});
