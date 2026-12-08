// Users, User Management and User Settings in the built app (M.ORCH-T3745). Run only when the owner asks:
// npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const users = {
  users: [
    { email: "jo@example.com", title: "Jo", signedIn: true, locked: false, runningClis: ["MindAttic.Orchestrator"] },
  ],
  credentials: [{ email: "jo@example.com", name: "Jo", hasCredential: true, message: "" }],
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: { state: { users }, methods: { "cmd.orgs.limit": () => true } },
});

test("the Users window lists each login and User Settings saves its cutoffs", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/people"));
  const list = window.getByRole("dialog", { name: "Users" });
  await expect(list.getByText("jo@example.com · signed in · 1 running CLI")).toBeVisible();
  await expect(list.getByRole("button", { name: "Delete jo@example.com" })).toBeDisabled();
  await list.getByRole("button", { name: "Settings for jo@example.com" }).click();
  const settings = window.getByRole("dialog", { name: "User Settings" });
  await settings.getByLabel("Weekly cutoff percent").fill("150");
  await settings.getByLabel("5-hour cutoff percent").fill("95");
  await settings.getByRole("button", { name: "Save" }).click();
  await expect(settings.getByRole("alert")).toHaveText("The weekly cutoff is a percent from 0 to 100.");
  expect(fakeHost.calls.count("cmd.orgs.limit")).toBe(0);
  await settings.getByLabel("Weekly cutoff percent").fill("85");
  await settings.getByRole("button", { name: "Save" }).click();
  const call = await fakeHost.calls.waitFor("cmd.orgs.limit");
  expect(call.params).toEqual({ email: "jo@example.com", weeklyPercent: 85, fiveHourPercent: 95 });
});

test("User Management shows whether a credential is saved, never a password", async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/users"));
  const modal = window.getByRole("dialog", { name: "User Management" });
  await expect(modal.getByText("Saved", { exact: true })).toBeVisible();
  await expect(modal.getByPlaceholder("Password")).toHaveCount(0);
  await modal.getByRole("textbox").fill("not-an-email");
  await expect(modal.getByText('Not an email: "not-an-email".')).toBeVisible();
  await expect(modal.getByRole("button", { name: "Add login" })).toBeDisabled();
});
