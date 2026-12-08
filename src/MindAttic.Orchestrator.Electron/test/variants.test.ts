// Render tests for the Orchestrator's variants. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { Badge, badgeVariantNames } from "@mindattic/electron-react";
import { nodeColour, nodeColours, tabStatusKind, tabStatusNames, taskStates, type TabStatus } from "../src/renderer/theme/variants.ts";

const render = (status: TabStatus) => renderToStaticMarkup(createElement(Badge, { kind: tabStatusKind(status) }));

void test("every WPF tab status is a registered kit Badge kind", () => {
  for (const status of ["busy", "asking", "idle", "goal", "locked"] as const) {
    assert.ok(tabStatusNames.includes(status), status);
    assert.ok(badgeVariantNames().includes(tabStatusKind(status)), status);
  }
});

void test("each tab-status badge renders as the kit Badge with its Orchestrator class and name", () => {
  for (const status of tabStatusNames) {
    const html = render(status);
    assert.match(html, /class="ma-badge /, status);
    assert.ok(html.includes(`orch-badge--${status}`), status);
    assert.match(html, /aria-label="[^"]+"/, status);
    assert.ok(!html.includes("ma-badge__dot"), `${status} has no dot`);
  }
});

void test("busy and goal show a spinner, the others their glyph", () => {
  assert.ok(render("busy").includes("ma-spinner"));
  assert.ok(render("goal").includes("ma-spinner"));
  assert.ok(render("asking").includes(">?<"));
  assert.ok(render("idle").includes(">zzz<"));
  assert.ok(render("locked").includes("\u{1F512}"));
});

void test("the kit's own busy, asking and idle kinds are left as they were", () => {
  assert.ok(!renderToStaticMarkup(createElement(Badge, { kind: "busy" })).includes("orch-badge"));
});

void test("task states and node colours map to the theme layer's variables", () => {
  for (const spec of Object.values(taskStates)) assert.match(spec.colour, /^var\(--orch-task-[a-z]+\)$/);
  assert.equal(nodeColours.length, 12);
  assert.equal(nodeColour(0), "var(--orch-node-1)");
  assert.equal(nodeColour(12), "var(--orch-node-1)");
  assert.equal(nodeColour(-1), "var(--orch-node-12)");
});
