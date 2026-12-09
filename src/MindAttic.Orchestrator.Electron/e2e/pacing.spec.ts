// Pacing and allocation (M.ORCH-T3773): panel/pacing over a fixture unattended slice sends only what the person sets.
// Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const email = "someone@example.com";
const unattended = {
  allocateOn: true,
  pacing: true,
  memory: "ok",
  logins: [
    {
      email,
      name: "Someone",
      state: "working",
      line: "Working M.ORCH-T1",
      until: null,
      fiveHourUsed: 40,
      fiveHourCutoffPercent: 98,
      weeklyUsed: 50,
      weeklyCutoffPercent: 90,
      allowedPastWeek: false,
      working: ["M.ORCH-T1"],
      queued: [],
      clis: [
        {
          sessionId: "s1",
          pid: 42,
          repo: "MindAttic.Orchestrator",
          login: email,
          allocate: true,
          allocateRepos: [],
          idle: false,
          node: null,
        },
      ],
    },
  ],
  unplaced: [],
};

test.use({
  appPath: ".",
  appName: "Orchestrator",
  fakeHostOptions: {
    state: { unattended },
    methods: {
      "cmd.users.lock": () => true,
      "cmd.orgs.allow": () => true,
      "cmd.unattended.pauseAll": () => true,
      "cmd.settings.set": () => true,
    },
  },
});

test("a login's cutoffs, allowance and CLIs show; Lock sends cmd.users.lock", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/pacing"));
  await expect(window.getByText("5-hour 40% of 98% · weekly 50% of 90%", { exact: false })).toBeVisible();
  await expect(window.getByText("/allocate on", { exact: false }).first()).toBeVisible();
  await expect(
    window.getByRole("button", { name: "Turn /allocate on or off for MindAttic.Orchestrator" }),
  ).toBeEnabled();
  expect(fakeHost.calls.count("cmd.allocate.set")).toBe(0);
  await window.getByRole("button", { name: `Lock ${email}` }).click();
  expect((await fakeHost.calls.waitFor("cmd.users.lock")).params).toEqual({ email, locked: true });
});

test("Allow past target sends cmd.orgs.allow for that login only when pressed", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/pacing"));
  await expect(window.getByText("Stops at its weekly cutoff", { exact: false })).toBeVisible();
  expect(fakeHost.calls.count("cmd.orgs.allow")).toBe(0);
  await window.getByRole("button", { name: `Allow ${email} past its weekly target` }).click();
  expect((await fakeHost.calls.waitFor("cmd.orgs.allow")).params).toEqual({ email });
});

test("Pause all and the pacing switch send only what was pressed", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/pacing"));
  await window.getByRole("button", { name: "Pause all: the master /allocate switch" }).click();
  await fakeHost.calls.waitFor("cmd.unattended.pauseAll");
  const pacing = window.getByRole("switch", { name: "Pacing" });
  await expect(pacing).toBeChecked();
  await pacing.click();
  expect((await fakeHost.calls.waitFor("cmd.settings.set")).params).toEqual({ setting: "Pacing", value: "false" });
});
