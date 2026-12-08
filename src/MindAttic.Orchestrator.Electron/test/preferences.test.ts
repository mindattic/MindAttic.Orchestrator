// The dashboard's preferences (M.ORCH-T3748): the font stack and the theme Core is sent. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { dashboardSettings, FONT_KEY, fontStack, themeSetting } from "../src/renderer/app/preferences.ts";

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

void test("Settings > Dashboard offers Core's two fonts, Segoe UI by default", () => {
  const field = dashboardSettings.fields?.find((f) => f.key === FONT_KEY);
  assert.ok(field?.type === "enum");
  assert.equal(field.default, "Segoe UI");
  assert.deepEqual(
    field.options.map((o) => o.value),
    ["Segoe UI", "Outfit"],
  );
});
