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
  fakeHostOptions: {
    state: { users },
    methods: {
      "cmd.orgs.limit": () => true,
      "cmd.users.rename": () => true,
      "cmd.users.signOut": () => true,
      "cmd.users.addLogin": () => true,
      "cmd.users.lock": () => true,
      "cmd.users.saveCredential": () => true,
    },
  },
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

test("Sign out, rename and Add login reach Core's login commands (M.ORCH-T4036)", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/people"));
  const list = window.getByRole("dialog", { name: "Users" });
  await list.getByRole("button", { name: "Sign out jo@example.com" }).click();
  expect((await fakeHost.calls.waitFor("cmd.users.signOut")).params).toEqual({ email: "jo@example.com" });
  await list.getByRole("button", { name: "Settings for jo@example.com" }).click();
  const settings = window.getByRole("dialog", { name: "User Settings" });
  await settings.getByLabel("Name").fill("Joanna");
  await settings.getByRole("button", { name: "Save" }).click();
  expect((await fakeHost.calls.waitFor("cmd.users.rename")).params).toEqual({
    email: "jo@example.com",
    newName: "Joanna",
  });

  await window.evaluate(() => (location.hash = "#/code/panel/users"));
  const modal = window.getByRole("dialog", { name: "User Management" });
  await modal.getByRole("textbox").fill("new@example.com");
  await modal.getByRole("button", { name: "Add login" }).click();
  expect((await fakeHost.calls.waitFor("cmd.users.addLogin")).params).toEqual({ email: "new@example.com" });
});

test("Lock and a credential's Save reach Core, the password never shown back (M.ORCH-T4037)", async ({
  window,
  fakeHost,
}) => {
  await window.evaluate(() => (location.hash = "#/code/panel/people"));
  const list = window.getByRole("dialog", { name: "Users" });
  await list.getByRole("button", { name: "Lock jo@example.com" }).click();
  expect((await fakeHost.calls.waitFor("cmd.users.lock")).params).toEqual({ email: "jo@example.com", locked: true });

  await window.evaluate(() => (location.hash = "#/code/panel/users"));
  const modal = window.getByRole("dialog", { name: "User Management" });
  await modal.getByRole("button", { name: "Edit the credential for Jo" }).click();
  await modal.getByLabel("Password for Jo").fill("s3cret");
  await modal.getByRole("button", { name: "Save" }).click();
  expect((await fakeHost.calls.waitFor("cmd.users.saveCredential")).params).toEqual({
    email: "jo@example.com",
    password: "s3cret",
  });
  await expect(modal.getByLabel("Password for Jo")).toHaveCount(0);
});
