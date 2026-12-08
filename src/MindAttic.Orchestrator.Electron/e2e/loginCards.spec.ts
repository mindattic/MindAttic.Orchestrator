// Login cards in the sidebar tree (M.ORCH-T3723). Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const email = "someone@example.com";

const sidebar = {
  machines: [
    {
      name: "PC1",
      nodeId: "pc1",
      isThis: true,
      online: true,
      logins: [
        {
          email,
          name: "Someone",
          signedInThere: true,
          showBars: true,
          canAdd: true,
          addDimmed: false,
          locked: false,
          off: false,
          expanded: true,
          clis: [],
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

const resetIn = (ms: number) => new Date(Date.now() + ms).toISOString();

const logins = {
  logins: [
    {
      email,
      displayName: "Someone",
      color: "#2E7D32",
      signedIn: true,
      locked: false,
      off: false,
      fiveHour: { used: 42, resetAt: resetIn(3 * 3_600_000 + 20 * 60_000), bar: 42, band: "mid" },
      weekly: { used: 71, resetAt: resetIn(2 * 86_400_000), bar: 71, band: "high" },
      billing: null,
      org: null,
    },
  ],
};

const charts = { charts: [{ email, fiveHour: null, weekly: null, fiveHourCutoffPercent: 98, weeklyCutoffPercent: 90 }] };

const orgs = {
  orgs: [
    { id: "default", name: "MindAttic", summary: "", waiting: 0, badge: "", tip: "" },
    { id: "other", name: "Other org", summary: "", waiting: 2, badge: "2", tip: "" },
  ],
  selectedId: "default",
  hasOrgs: true,
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: { state: { sidebar, logins, charts, orgs }, methods: { "cmd.login.setColour": () => true, "cmd.orgs.switch": () => true } },
});

test("a login card shows its weekly bar with its cutoff and countdown", async ({ window }) => {
  const weekly = window.getByRole("progressbar", { name: /^Weekly: 71% used, resets in 1d 23hr \d+m; cutoff 90%$/ });
  await expect(weekly).toHaveAttribute("aria-valuenow", "71");
});

test("the login menu has WPF's items, User Settings and Change Color enabled", async ({ window }) => {
  await window.getByRole("button", { name: "More actions for Someone" }).click();
  const menu = window.getByRole("menu", { name: "Someone's login" });
  await expect(menu.getByRole("menuitem", { name: "User Settings…" })).toBeEnabled();
  await expect(menu.getByRole("menuitem", { name: "Open Project…" })).toBeDisabled();
  await expect(menu.getByRole("menuitem", { name: "Change Color" })).toBeEnabled();
});

test("Change Color offers the swatches, the login's own checked, and sends the one picked", async ({ window, fakeHost }) => {
  await window.getByRole("button", { name: "More actions for Someone" }).click();
  await window.getByRole("menu", { name: "Someone's login" }).getByRole("menuitem", { name: "Change Color" }).click();
  await expect(window.getByRole("menuitemcheckbox", { name: "Green (#2E7D32)" })).toHaveAttribute("aria-checked", "true");
  await window.getByRole("menuitemcheckbox", { name: "Blue (#1565C0)" }).click();
  expect((await fakeHost.calls.waitFor("cmd.login.setColour")).params).toEqual({ login: email, colour: "#1565C0" });
});

test("the org strip shows every org, the shown one pressed", async ({ window }) => {
  const strip = window.getByRole("group", { name: "Organizations" });
  await expect(strip.getByRole("button", { name: "MindAttic" })).toHaveAttribute("aria-pressed", "true");
  await expect(strip.getByRole("button", { name: "Other org 2" })).toHaveAttribute("aria-pressed", "false");
});

test("pressing another org's pill switches to it", async ({ window, fakeHost }) => {
  await window.getByRole("group", { name: "Organizations" }).getByRole("button", { name: "Other org 2" }).click();
  expect((await fakeHost.calls.waitFor("cmd.orgs.switch")).params).toEqual({ orgId: "other" });
});
