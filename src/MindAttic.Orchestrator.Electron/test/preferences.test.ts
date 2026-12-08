// The dashboard's preferences (M.ORCH-T3748): the font stack and the theme Core is sent. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { dashboardSettings, FONT_KEY, fontChoice, fontStack, themeSetting, themeToFollow } from "../src/renderer/app/preferences.ts";

void test("the font follows WPF's FontChoice: Outfit by name in any case, else Segoe UI", () => {
  assert.match(fontStack("Outfit"), /^'Outfit', 'Segoe UI'/);
  assert.match(fontStack(" outfit "), /^'Outfit'/);
  assert.match(fontStack("Segoe UI"), /^'Segoe UI'/);
  assert.match(fontStack(undefined), /^'Segoe UI'/);
  assert.match(fontStack("Comic Sans"), /^'Segoe UI'/);
});

void test("a kit theme is sent to Core as its kind; System isn't sent", () => {
  assert.equal(themeSetting("dark"), "Dark");
  assert.equal(themeSetting("light"), "Light");
  assert.equal(themeSetting("synthwave"), "Dark");
  assert.equal(themeSetting("sakura"), "Light");
  assert.equal(themeSetting("system"), undefined);
});

void test("the settings' font is one of this window's two choices", () => {
  assert.equal(fontChoice("Outfit"), "Outfit");
  assert.equal(fontChoice(" outfit "), "Outfit");
  assert.equal(fontChoice("Segoe UI"), "Segoe UI");
  assert.equal(fontChoice("Comic Sans"), "Segoe UI");
});

void test("the settings' theme is followed unless this window already has that kind", () => {
  assert.equal(themeToFollow("Light", "dark", true), "light");
  assert.equal(themeToFollow("Dark", "sakura", false), "dark");
  assert.equal(themeToFollow("Dark", "synthwave", false), undefined);
  assert.equal(themeToFollow("Light", "sakura", true), undefined);
});

void test("System is kept when the app opens and follows a later change of the setting", () => {
  assert.equal(themeToFollow("Light", "system", true), undefined);
  assert.equal(themeToFollow("Light", "system", false), "light");
  assert.equal(themeToFollow("Dark", "system", false), "dark");
});

void test("Settings > Dashboard offers Core's two fonts, Segoe UI by default", () => {
  const field = dashboardSettings.fields?.find((f) => f.key === FONT_KEY);
  assert.ok(field?.type === "enum");
  assert.equal(field.default, "Segoe UI");
  assert.deepEqual(
    field.options.map((o) => o.value),
    ["Segoe UI", "Outfit"],
  );
});
