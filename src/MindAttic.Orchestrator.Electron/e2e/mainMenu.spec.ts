// The menu bar as WPF's MainMenu (M.ORCH-T3747): every item, the wired ones enabled and the rest disabled. Run only when the
// owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: {
    state: { "host.info": { machine: "DESKTOP", nodeId: "", appVersion: "v884", build: "Release", uptimeSeconds: 5 } },
    methods: { "cmd.settings.openVault": () => true },
  },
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
    "About",
  ],
  Settings: ["Vault"],
  Shells: ["Command Prompt (Admin)", "PowerShell (Admin)"],
} as const;

const disabled = {
  Dashboard: ["Team Wall", "Quick Save All", "Quick Load All"],
  Settings: ["Project settings", "Provider", "Model"],
  Shells: ["Restart Daemon"],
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
  test(`${menu} shows the items still to come disabled`, async ({ window }) => {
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
