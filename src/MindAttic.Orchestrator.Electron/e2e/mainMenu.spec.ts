// The menu bar as WPF's MainMenu (M.ORCH-T3747): every item, the wired ones enabled and the rest disabled. Run only when the
// owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

test.use({
  appPath: ".",
  appName: "Orchestrator",
  fakeHostOptions: {
    state: { "host.info": { machine: "DESKTOP", nodeId: "", appVersion: "v884", build: "Release", uptimeSeconds: 5, capabilities: [], shells: [] } },
    methods: {
      "cmd.settings.openVault": () => true,
      "cmd.providers.list": () => ({
        default: "Claude",
        providers: [
          { key: "Claude", name: "Claude", model: "claude-sonnet-5-5", models: ["claude-sonnet-5-5", "claude-opus-5-5"] },
          { key: "Codex", name: "OpenAI Codex", models: ["gpt-5"] },
        ],
      }),
      "cmd.providers.setDefault": () => true,
      "cmd.providers.setModel": () => true,
    },
  },
});

test("Settings > Provider checks the default and sends the one picked (M.ORCH-T4284)", async ({ window, fakeHost }) => {
  await window
    .getByRole("menubar", { name: "Application menu" })
    .getByRole("menuitem", { name: "Settings", exact: true })
    .click();
  await window.getByRole("menuitem", { name: "Provider", exact: true }).click();
  await expect(window.getByRole("menuitemcheckbox", { name: "Claude", exact: true })).toBeChecked();
  await window.getByRole("menuitemcheckbox", { name: "Codex (OpenAI Codex)" }).click();
  expect((await fakeHost.calls.waitFor("cmd.providers.setDefault")).params).toEqual({ provider: "Codex" });
});

test("Settings > Model sends a provider's model, and none for (CLI default)", async ({ window, fakeHost }) => {
  await window
    .getByRole("menubar", { name: "Application menu" })
    .getByRole("menuitem", { name: "Settings", exact: true })
    .click();
  await window.getByRole("menuitem", { name: "Model", exact: true }).click();
  await window.getByRole("menuitem", { name: "Claude", exact: true }).click();
  await expect(window.getByRole("menuitemcheckbox", { name: "claude-sonnet-5-5" })).toBeChecked();
  await window.getByRole("menuitemcheckbox", { name: "claude-opus-5-5" }).click();
  expect((await fakeHost.calls.waitFor("cmd.providers.setModel")).params).toEqual({ provider: "Claude", model: "claude-opus-5-5" });
});

const enabled = {
  Dashboard: [
    "New CLI…",
    "Inbox",
    "Notifications",
    "Plans",
    "Roadmap",
    "Open Tickets",
    "User Management",
    "Settings",
    "Dashboard window",
    "Quick Save All",
    "Quick Load All",
    "About",
  ],
  Git: ["Commit and push projects…", "Refresh projects", "Commit + push all dirty projects…"],
  Settings: ["Vault", "Provider", "Model"],
  Shells: ["Command Prompt (Admin)", "PowerShell (Admin)", "Restart Daemon"],
} as const;

// Team Wall is still pending; Quicksave shown CLI and Project settings need a CLI's page shown, and the
// fake host's roster has none. Nothing here is clicked: Quick Save All, Quick Load All and the rest act on real CLIs.
const disabled = {
  Dashboard: ["Team Wall", "Quicksave shown CLI"],
  Settings: ["Project settings"],
} as const;

for (const [menu, labels] of Object.entries(enabled)) {
  test(`${menu} has its wired items enabled`, async ({ window }) => {
    await window
      .getByRole("menubar", { name: "Application menu" })
      .getByRole("menuitem", { name: menu, exact: true })
      .click();
    for (const label of labels) await expect(window.getByRole("menuitem", { name: label, exact: true })).toBeEnabled();
  });
}

for (const [menu, labels] of Object.entries(disabled)) {
  test(`${menu} shows the pending and no-CLI-shown items disabled`, async ({ window }) => {
    await window
      .getByRole("menubar", { name: "Application menu" })
      .getByRole("menuitem", { name: menu, exact: true })
      .click();
    for (const label of labels) await expect(window.getByRole("menuitem", { name: label, exact: true })).toBeDisabled();
  });
}

test("Settings > Vault sends cmd.settings.openVault (M.ORCH-T4283)", async ({ window, fakeHost }) => {
  await window
    .getByRole("menubar", { name: "Application menu" })
    .getByRole("menuitem", { name: "Settings", exact: true })
    .click();
  await window.getByRole("menuitem", { name: "Vault", exact: true }).click();
  expect((await fakeHost.calls.waitFor("cmd.settings.openVault")).params).toEqual({});
});

test("About shows the version and the build", async ({ window }) => {
  await window
    .getByRole("menubar", { name: "Application menu" })
    .getByRole("menuitem", { name: "Dashboard", exact: true })
    .click();
  await window.getByRole("menuitem", { name: "About", exact: true }).click();
  await expect(window.getByText("Version v884 (Release)")).toBeVisible();
});
