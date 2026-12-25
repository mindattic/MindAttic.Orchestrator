// Users, User Management and User Settings (M.ORCH-T3745). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  credentialState,
  deleteLoginTip,
  emailProblem,
  limitParams,
  loginCount,
  percentOf,
  userFacts,
  type UserRow,
} from "../src/renderer/people/people.ts";

const user: UserRow = { email: "jo@example.com", title: "Jo", signedIn: true, locked: false, runningClis: [] };

void test("an email is checked as Core checks it", () => {
  assert.equal(emailProblem("jo@example.com"), undefined);
  for (const bad of ["jo", "@example.com", "jo@", "jo @example.com", "a@"])
    assert.equal(emailProblem(bad), `Not an email: "${bad}".`);
});

void test("a cutoff is blank (kept) or a percent from 0 to 100", () => {
  assert.deepEqual(percentOf(" ", "weekly"), {});
  assert.deepEqual(percentOf("85", "weekly"), { value: 85 });
  assert.equal(percentOf("101", "weekly").problem, "The weekly cutoff is a percent from 0 to 100.");
  assert.equal(percentOf("lots", "5-hour").problem, "The 5-hour cutoff is a percent from 0 to 100.");
});

void test("Save sends cmd.orgs.limit with only the cutoffs given", () => {
  assert.deepEqual(limitParams("jo@example.com", "90", "98"), {
    params: { email: "jo@example.com", weeklyPercent: 90, fiveHourPercent: 98 },
  });
  assert.deepEqual(limitParams("jo@example.com", "", "95"), {
    params: { email: "jo@example.com", fiveHourPercent: 95 },
  });
});

void test("Save refuses what Core's check would", () => {
  assert.equal(limitParams("jo@example.com", "", "").problem, "Give a weekly or 5-hour percentage, or reset.");
  assert.equal(limitParams("jo@example.com", "120", "").problem, "The weekly cutoff is a percent from 0 to 100.");
  assert.equal(limitParams("nobody", "90", "").problem, 'Not an email: "nobody".');
});

void test("a Users row says who, signed in or out, locked and running CLIs", () => {
  assert.equal(userFacts(user), "jo@example.com · signed in");
  assert.equal(
    userFacts({ ...user, signedIn: false, locked: true, runningClis: ["A", "B"] }),
    "jo@example.com · signed out · locked · 2 running CLIs",
  );
  assert.equal(userFacts({ ...user, plan: "Team · Max" }), "jo@example.com · signed in · Team · Max");
  assert.equal(userFacts({ ...user, signedIn: false, plan: "Ultra" }), "jo@example.com · signed out");
  assert.equal(loginCount([user]), "1 login.");
  assert.equal(loginCount([user, user]), "2 logins.");
});

void test("a credential row never shows a password, only whether one is saved", () => {
  assert.equal(credentialState({ hasCredential: true, message: "" }), "Saved");
  assert.equal(credentialState({ hasCredential: false, message: "Deleted." }), "None saved · Deleted.");
});

void test("Delete says to close the login's running CLIs first (M.ORCH-T4037)", () => {
  assert.equal(deleteLoginTip({ runningClis: ["A"] }), "Close its running CLI first");
  assert.equal(deleteLoginTip({ runningClis: ["A", "B"] }), "Close its 2 running CLIs first");
  assert.match(deleteLoginTip(user), /backup/);
});
