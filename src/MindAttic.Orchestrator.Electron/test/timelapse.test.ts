// The timelapse frame Main hands over (M.ORCH-T4068). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { framePng } from "../src/shared/timelapse.ts";

void test("a capture's bytes go over in base64", () => {
  assert.equal(framePng(Uint8Array.from([0x89, 0x50, 0x4e, 0x47])), "iVBORw==");
});

void test("an empty capture is no frame", () => {
  assert.equal(framePng(undefined), undefined);
  assert.equal(framePng(new Uint8Array(0)), undefined);
});
