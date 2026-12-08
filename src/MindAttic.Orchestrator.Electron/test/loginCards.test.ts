// Login cards' bars, countdowns and menu over fixture slices (M.ORCH-T3723). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  bandTone,
  barValue,
  cardOf,
  chartOf,
  colourChoices,
  countdown,
  loginMenuEntries,
  usageTip,
  type LoginCardEntry,
  type LoginChart,
  type UsageWindow,
} from "../src/renderer/sidebar/loginCards.ts";

const now = Date.parse("2026-12-08T12:00:00Z");
const window = (used: number | null, band: UsageWindow["band"], resetAt: string | null = null): UsageWindow => ({ used, resetAt, bar: Math.max(0, used ?? 0), band });

const card: LoginCardEntry = {
  email: "Someone@Example.com",
  displayName: "Someone",
  color: "#2E7D32",
  signedIn: true,
  locked: false,
  off: false,
  fiveHour: window(42, "mid", "2026-12-08T15:14:30Z"),
  weekly: window(71, "high", "2026-12-10T15:14:00Z"),
  billing: null,
  org: null,
};

const chart: LoginChart = { email: "someone@example.com", fiveHour: null, weekly: null, fiveHourCutoffPercent: 98, weeklyCutoffPercent: 90 };

void test("bars tone by Core's band: low good, mid plain, high warns", () => {
  assert.equal(bandTone("low"), "good");
  assert.equal(bandTone("mid"), "accent");
  assert.equal(bandTone("high"), "warn");
});

void test("a bar's fill stays within 0 to 100", () => {
  assert.equal(barValue(window(42, "mid")), 42);
  assert.equal(barValue({ ...window(130, "high"), bar: 130 }), 100);
  assert.equal(barValue(window(null, "low")), 0);
});

void test("countdowns read days, hours and minutes, rounded down, as WPF's", () => {
  assert.equal(countdown("2026-12-08T15:14:30Z", now), "3hr 14m");
  assert.equal(countdown("2026-12-10T15:14:00Z", now), "2d 3hr 14m");
  assert.equal(countdown("2026-12-08T12:09:59Z", now), "9m");
  assert.equal(countdown("2026-12-09T12:00:00Z", now), "1d 0hr 0m");
  assert.equal(countdown("2026-12-08T11:00:00Z", now), "0m");
  assert.equal(countdown(null, now), undefined);
  assert.equal(countdown("not a time", now), undefined);
});

void test("a bar's tip has the used share, the countdown and the login's own cutoff", () => {
  assert.equal(usageTip("5-hour", card.fiveHour, 98, now), "5-hour: 42% used, resets in 3hr 14m; cutoff 98%");
  assert.equal(usageTip("Weekly", window(null, "low"), undefined, now), "Weekly: no reading yet");
});

void test("cards and charts are found by email, any case", () => {
  assert.equal(cardOf({ logins: [card] }, "someone@example.com"), card);
  assert.equal(cardOf(undefined, "someone@example.com"), undefined);
  assert.equal(chartOf([chart], "SOMEONE@example.com"), chart);
});

void test("the login menu is WPF's items; Open Project, User Settings and Change Color run here, and only signed in", () => {
  const entries = loginMenuEntries(card);
  assert.deepEqual(entries.map((e) => e.label), ["Open Project…", "Refresh projects", "Discover projects…", "User Settings…", "Change Color"]);
  assert.deepEqual(entries.filter((e) => e.enabled).map((e) => e.id), ["login.openProject", "login.refreshProjects", "login.discoverProjects", "login.userSettings", "login.changeColor"]);
  assert.equal(loginMenuEntries({ signedIn: true, locked: true }).find((e) => e.id === "login.openProject")?.enabled, false);
  assert.ok(entries.filter((e) => !e.enabled).every((e) => e.toolTip));
  assert.equal(loginMenuEntries({ signedIn: false, locked: false }).some((e) => e.enabled), false);
  assert.equal(loginMenuEntries(undefined).some((e) => e.enabled), false);
});

void test("Change Color offers every swatch, the one in force checked, then the login's own colour", () => {
  const picked = colourChoices("#1565c0");
  assert.equal(picked.length, 13);
  assert.deepEqual(picked.filter((c) => c.checked).map((c) => c.colour), ["#1565C0"]);
  assert.deepEqual(picked.at(-1), { label: "Their own colour", colour: null, checked: false });
  assert.deepEqual(colourChoices("#123456").filter((c) => c.checked).map((c) => c.colour), [null]);
  assert.deepEqual(colourChoices(null).filter((c) => c.checked).map((c) => c.colour), [null]);
});
