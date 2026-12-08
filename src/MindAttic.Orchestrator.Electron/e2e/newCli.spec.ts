// Dashboard > New CLI… starts a CLI through cmd.cli.new (M.ORCH-T3741). Run only when the owner asks: npm run test:e2e,
// after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const window5 = { used: 10, resetAt: null, bar: 10, band: "low" };
const card = (email: string, displayName: string) => ({
  email,
  displayName,
  color: null,
  signedIn: true,
  locked: false,
  off: false,
  fiveHour: window5,
  weekly: window5,
  billing: null,
  org: null,
});

const logins = { logins: [card("api-key@mindattic.vault", "API key"), card("ryan@example.com", "Ryan")] };
const repos = {
  repos: [
    { name: "MindAttic.Orchestrator", path: "D:/Projects/MindAttic/MindAttic.Orchestrator", state: "dormant", openTickets: 3, tokensToday: 0, tokensText: "", stateLabel: "", subtitle: "", headline: "" },
  ],
  queue: [],
};
const providers = [
  { key: "Claude", name: "Claude Code", models: ["claude-sonnet-5-5", "claude-opus-4-8"] },
  { key: "Codex", name: "OpenAI Codex", models: [] },
];

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: { state: { logins, repos }, methods: { "cmd.cli.providers": () => providers, "cmd.cli.new": () => true } },
});

test("New CLI starts on a person's login, never the API key by default", async ({ window, fakeHost }) => {
  await window.getByRole("menubar", { name: "Application menu" }).getByRole("menuitem", { name: "Dashboard", exact: true }).click();
  await window.getByRole("menuitem", { name: "New CLI…", exact: true }).click();
  const dialog = window.getByRole("dialog", { name: "New CLI" });
  await expect(dialog.getByRole("combobox", { name: "Login" })).toContainText("Ryan");
  await expect(dialog.getByRole("button", { name: "Start" })).toBeDisabled();
  await dialog.getByRole("combobox", { name: "Repo or folder" }).fill("MindAttic.Orchestrator");
  await dialog.getByRole("radio", { name: "Chat" }).check();
  await dialog.getByRole("checkbox", { name: "Run as administrator" }).check();
  await dialog.getByRole("button", { name: "Start" }).click();
  const call = await fakeHost.calls.waitFor("cmd.cli.new");
  expect(call.params).toEqual({ login: "ryan@example.com", repo: "MindAttic.Orchestrator", provider: "Claude", model: "claude-sonnet-5-5", kind: "chat", elevated: true });
  await expect(dialog).toBeHidden();
});

test("a provider that can't open as a chat leaves Chat disabled", async ({ window }) => {
  await window.getByRole("menubar", { name: "Application menu" }).getByRole("menuitem", { name: "Dashboard", exact: true }).click();
  await window.getByRole("menuitem", { name: "New CLI…", exact: true }).click();
  const dialog = window.getByRole("dialog", { name: "New CLI" });
  await dialog.getByRole("combobox", { name: "Provider" }).click();
  await window.getByRole("option", { name: "OpenAI Codex" }).click();
  await expect(dialog.getByRole("radio", { name: "Chat" })).toBeDisabled();
});
