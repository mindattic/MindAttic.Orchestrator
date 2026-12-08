// The Organizations switcher and the billing destination picker (M.ORCH-T3746). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  billingModes,
  billingParams,
  currentMode,
  needsConfirm,
  orgFacts,
  shownMode,
  switchParams,
  type OrgsSlice,
} from "../src/renderer/people/orgsBilling.ts";

const orgs: OrgsSlice = {
  orgs: [
    { id: "default", name: "MindAttic", summary: "3 people", waiting: 0, badge: "", tip: "MindAttic: 3 people" },
    { id: "side", name: "Side", summary: "1 person", waiting: 2, badge: "2", tip: "Side: 1 person. 2 need you." },
  ],
  selectedId: "default",
  hasOrgs: true,
};

void test("Show sends cmd.orgs.switch for another org only", () => {
  assert.deepEqual(switchParams(orgs, "side"), { orgId: "side" });
  assert.equal(switchParams(orgs, "default"), undefined);
  assert.equal(switchParams(orgs, "gone"), undefined);
  assert.equal(switchParams(undefined, "side"), undefined);
});

void test("an org row says who's in it and how many need you", () => {
  assert.equal(orgFacts({ summary: "3 people", waiting: 0 }), "3 people");
  assert.equal(orgFacts({ summary: "1 person", waiting: 1 }), "1 person · 1 needs you");
  assert.equal(orgFacts({ summary: "", waiting: 2 }), "2 need you");
});

void test("Apply sends cmd.billing.set for the destination the person picked", () => {
  assert.deepEqual(billingParams({ mode: "team" }, "api"), { mode: "api" });
  assert.deepEqual(billingParams({ mode: "api" }, "team"), { mode: "team" });
  assert.deepEqual(billingParams({ mode: null }, "team"), { mode: "team" });
});

void test("nothing is sent without a pick, or for the destination billing now", () => {
  for (const mode of ["team", "api", null, "other"]) assert.equal(billingParams({ mode }, undefined), undefined);
  assert.equal(billingParams(undefined, undefined), undefined);
  assert.equal(billingParams({ mode: "team" }, "team"), undefined);
  assert.equal(billingParams({ mode: "api" }, "api"), undefined);
});

void test("the API key is never shown chosen on its own", () => {
  assert.equal(shownMode(undefined, undefined), undefined);
  assert.equal(shownMode({ mode: null }, undefined), undefined);
  assert.equal(shownMode({ mode: "other" }, undefined), undefined);
  assert.equal(shownMode({ mode: "team" }, undefined), "team");
  assert.equal(shownMode({ mode: "api" }, undefined), "api");
  assert.equal(shownMode({ mode: "team" }, "api"), "api");
  assert.equal(currentMode({ mode: "API" }), undefined);
});

void test("only the switch to the API key asks first", () => {
  assert.equal(needsConfirm({ mode: "api" }), true);
  assert.equal(needsConfirm({ mode: "team" }), false);
  assert.deepEqual(
    billingModes.map((entry) => entry.mode),
    ["team", "api"],
  );
});
