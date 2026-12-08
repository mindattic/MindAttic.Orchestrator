// The window handle Main hands to cmd.desktop.pin (M.ORCH-T4066). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { windowHandleText } from "../src/shared/windowHandle.ts";

void test("a 64-bit handle reads little-endian in decimal", () => {
  assert.equal(windowHandleText(Uint8Array.from([0x34, 0x12, 0x0a, 0, 0, 0, 0, 0])), String(0x0a1234));
});

void test("a 32-bit handle reads too", () => {
  assert.equal(windowHandleText(Uint8Array.from([0x01, 0x02, 0, 0])), String(0x0201));
});

void test("an empty, zero or odd-sized buffer is no handle", () => {
  assert.equal(windowHandleText(undefined), undefined);
  assert.equal(windowHandleText(new Uint8Array(8)), undefined);
  assert.equal(windowHandleText(new Uint8Array(3)), undefined);
});
