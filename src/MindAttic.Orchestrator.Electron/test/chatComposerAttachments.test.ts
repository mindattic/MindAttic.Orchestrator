// The chat composer's attachments (M.ORCH-T3674): a pasted image becomes an image chip, a dropped file a file chip by
// its path, a chip can be removed, too large or unknown files are refused with a message, and the chips go as chat.send's
// attachments. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  addAttachments,
  attachmentPlan,
  attachmentsPayload,
  base64Of,
  fileAttachment,
  getAttachments,
  imageAttachment,
  imageMaxBytes,
  removeAttachment,
  setAttachments,
  thumbnailSrc,
} from "../src/renderer/chat/composer/attachments.ts";
import { canSend, composerKeyAction } from "../src/renderer/chat/composer/keys.ts";

void test("a pasted PNG with no name or path is read as an image chip named Pasted image", () => {
  assert.deepEqual(attachmentPlan({ name: "", type: "image/png", size: 1200 }), { kind: "image" });
  const chip = imageAttachment("", "image/png", base64Of(new Uint8Array([137, 80, 78, 71])), 4);
  assert.equal(chip.name, "Pasted image");
  assert.equal(thumbnailSrc(chip), "data:image/png;base64,iVBORw==");
});

void test("a dropped file goes by its path and is named by its last part", () => {
  assert.deepEqual(attachmentPlan({ name: "notes.md", type: "text/markdown", size: 10, path: "D:\\repo\\docs\\notes.md" }), {
    kind: "file",
    path: "D:\\repo\\docs\\notes.md",
  });
  const chip = fileAttachment("D:\\repo\\docs\\notes.md");
  assert.equal(chip.name, "notes.md");
});

void test("an image too large, an image of another type with no path and a file with no path are refused", () => {
  const big = attachmentPlan({ name: "big.png", type: "image/png", size: imageMaxBytes + 1 });
  assert.match(big.kind === "refused" ? big.reason : "", /big\.png is \d+ KB; a chat's images are held to 5120 KB/);
  assert.equal(attachmentPlan({ name: "a.bmp", type: "image/bmp", size: 10 }).kind, "refused");
  assert.deepEqual(attachmentPlan({ name: "a.bmp", type: "image/bmp", size: 10, path: "D:\\a.bmp" }), {
    kind: "file",
    path: "D:\\a.bmp",
  });
  assert.equal(attachmentPlan({ name: "x.txt", type: "text/plain", size: 10 }).kind, "refused");
  assert.equal(attachmentPlan({ name: "e.png", type: "image/png", size: 0 }).kind, "refused");
});

void test("adding skips the same path or image and refuses past the limit", () => {
  const a = fileAttachment("D:\\r\\a.ts");
  const first = addAttachments([], [a, fileAttachment("d:\\R\\A.ts"), imageAttachment("p", "image/png", "AAAA", 3)]);
  assert.equal(first.list.length, 2);
  assert.equal(first.refused, null);
  const full = addAttachments(first.list, [fileAttachment("D:\\r\\b.ts"), fileAttachment("D:\\r\\c.ts")], 3);
  assert.equal(full.list.length, 3);
  assert.match(full.refused ?? "", /holds 3 attachments; 1 more were left out/);
});

void test("removing a chip drops only that chip", () => {
  const a = fileAttachment("D:\\r\\a.ts");
  const b = fileAttachment("D:\\r\\b.ts");
  assert.deepEqual(removeAttachment([a, b], a.id), [b]);
  assert.deepEqual(removeAttachment([a, b], "missing"), [a, b]);
});

void test("the payload is chat.send's attachments in order, undefined with none", () => {
  const list = [imageAttachment("p.png", "image/png", "AAAA", 3), fileAttachment("D:\\r\\a.ts")];
  assert.deepEqual(attachmentsPayload(list), [
    { kind: "image", mediaType: "image/png", dataBase64: "AAAA" },
    { kind: "file", path: "D:\\r\\a.ts" },
  ]);
  assert.equal(attachmentsPayload([]), undefined);
});

void test("a message of attachments alone can be sent, and Enter sends it", () => {
  assert.equal(canSend("", null), false);
  assert.equal(canSend("  ", null, 1), true);
  assert.equal(canSend("", "Disconnected", 1), false);
  const enter = { key: "Enter", shiftKey: false, ctrlKey: false, altKey: false, metaKey: false, isComposing: false };
  assert.equal(composerKeyAction(enter, { draft: "", running: false, disabledReason: null, lastMessage: null, attachments: 2 }), "send");
});

void test("chips are kept per chat", () => {
  const a = fileAttachment("D:\\r\\a.ts");
  setAttachments("chat-1", [a]);
  assert.deepEqual(getAttachments("chat-1"), [a]);
  assert.deepEqual(getAttachments("chat-2"), []);
  setAttachments("chat-1", []);
  assert.deepEqual(getAttachments("chat-1"), []);
});
