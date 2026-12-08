// Render tests for the Orchestrator's variant registries. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { Badge } from "@mindattic/electron-react";
import {
  nodeColour,
  nodeColours,
  registerTabStatusBadge,
  tabStatusBadge,
  tabStatusBadgeNames,
  taskStates,
} from "../src/renderer/theme/variants.ts";

const render = (name: string) => renderToStaticMarkup(createElement(Badge, tabStatusBadge(name)));

void test("every WPF tab-status badge is registered", () => {
  for (const name of ["busy", "asking", "idle", "goal", "locked"]) assert.ok(tabStatusBadgeNames().includes(name), name);
});

void test("each tab-status badge renders as the kit Badge with its Orchestrator class and name", () => {
  for (const name of tabStatusBadgeNames()) {
    const html = render(name);
    assert.match(html, /class="ma-badge /, name);
    assert.ok(html.includes(`orch-badge--${name}`), name);
    assert.match(html, /aria-label="[^"]+"/, name);
    assert.ok(!html.includes("ma-badge__dot"), `${name} has no dot`);
  }
});

void test("busy and goal show a spinner, the others their glyph", () => {
  assert.ok(render("busy").includes("ma-spinner"));
  assert.ok(render("goal").includes("ma-spinner"));
  assert.ok(render("asking").includes(">?<"));
  assert.ok(render("idle").includes(">zzz<"));
  assert.ok(render("locked").includes("\u{1F512}"));
});

void test("an unknown badge name throws, a registered one renders", () => {
  assert.throws(() => tabStatusBadge("nope"), RangeError);
  registerTabStatusBadge("test-only", { kind: "info", className: "orch-badge orch-badge--test-only", label: "Test", content: () => "T" });
  assert.ok(render("test-only").includes("orch-badge--test-only"));
});

void test("task states and node colours map to the theme layer's variables", () => {
  for (const spec of Object.values(taskStates)) assert.match(spec.colour, /^var\(--orch-task-[a-z]+\)$/);
  assert.equal(nodeColours.length, 12);
  assert.equal(nodeColour(0), "var(--orch-node-1)");
  assert.equal(nodeColour(12), "var(--orch-node-1)");
  assert.equal(nodeColour(-1), "var(--orch-node-12)");
});
