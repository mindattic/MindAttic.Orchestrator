// Electron main's entry (M.ORCH-T4041): a top-level await of createApp keeps the ES module main from finishing, so
// Electron's ready event never fires and the window never opens. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";

void test("main calls createApp without a top-level await", () => {
  const source = readFileSync(new URL("../src/main/index.ts", import.meta.url), "utf8");
  assert.doesNotMatch(source, /^(?:const|let|var)?[^\n]*\bawait\s+createApp\b/m);
  assert.match(source, /^void createApp\(/m);
});
