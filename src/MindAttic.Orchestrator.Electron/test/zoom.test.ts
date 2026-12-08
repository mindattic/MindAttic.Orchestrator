// The window zoom keys' step and bounds, as WPF's ZoomLevel (M.ORCH-T4101). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { clampZoom, steppedZoom, ZOOM } from "../src/renderer/shell/zoom.ts";

void test("a step is 10% in or out, without drift", () => {
  assert.equal(steppedZoom(1, 1), 1.1);
  assert.equal(steppedZoom(1, -1), 0.9);
  let factor = 1;
  for (let i = 0; i < 3; i++) factor = steppedZoom(factor, 1);
  assert.equal(factor, 1.3);
});

void test("zoom stays within 80% and 200%; a NaN is 100%", () => {
  assert.equal(steppedZoom(ZOOM.max, 1), 2);
  assert.equal(steppedZoom(ZOOM.min, -1), 0.8);
  assert.equal(clampZoom(5), 2);
  assert.equal(clampZoom(0.25), 0.8);
  assert.equal(clampZoom(Number.NaN), 1);
});
