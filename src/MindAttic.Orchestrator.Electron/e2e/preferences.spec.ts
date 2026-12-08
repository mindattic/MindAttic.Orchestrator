// The dashboard's preferences (M.ORCH-T3748): Settings > Dashboard's font applies to the page and a font or theme change is
// sent to Core. Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: { methods: { "cmd.settings.set": () => true } },
});

test.describe("with the preferences slice (M.ORCH-T4283)", () => {
  test.use({
    fakeHostOptions: { state: { preferences: { theme: "Dark", font: "Outfit" } }, methods: { "cmd.settings.set": () => true } },
  });

  test("the font the settings hold is followed", async ({ window }) => {
    await expect
      .poll(() => window.evaluate(() => document.documentElement.style.getPropertyValue("--ma-font-family")))
      .toContain("Outfit");
  });
});

test("the font applies to the page and is sent to Core", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/settings"));
  await window.getByLabel("Font").selectOption("Outfit");
  await expect
    .poll(() => window.evaluate(() => document.documentElement.style.getPropertyValue("--ma-font-family")))
    .toContain("Outfit");
  expect((await fakeHost.calls.waitFor("cmd.settings.set")).params).toEqual({ setting: "Font", value: "Outfit" });
});

test("a theme picked in Appearance is sent to Core as Dark or Light", async ({ window, fakeHost }) => {
  await window.evaluate(() => (location.hash = "#/settings"));
  await window.getByRole("radio", { name: "Light", exact: true }).click();
  expect((await fakeHost.calls.waitFor("cmd.settings.set")).params).toEqual({ setting: "Theme", value: "Light" });
});
