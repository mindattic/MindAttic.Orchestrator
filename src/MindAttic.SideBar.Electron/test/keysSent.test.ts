import assert from "node:assert/strict";
import { test } from "node:test";
import { keysWarning, severalQuestions } from "../src/renderer/sidebar/keysSent.ts";

void test("an answer that was sent warns of nothing, one refused says why, and one not known says it may have been sent (M.ORCH-T5571)", () => {
  assert.equal(keysWarning({ outcome: "sent", why: null }, "Docs"), undefined);
  assert.deepEqual(keysWarning({ outcome: "notSent", why: "it asks something else now" }, "Docs"), {
    title: "Not sent",
    message: "Docs: it asks something else now.",
  });
  assert.equal(keysWarning({ outcome: "unknown", why: "it didn't answer" }, "Docs")?.title, "May have been sent");
  assert.equal(keysWarning(undefined, "Docs")?.title, "May have been sent");
});

void test("only several questions take more than one answer (M.ORCH-T5574)", () => {
  assert.equal(severalQuestions("2 questions: Which drive? | Which branch?"), true);
  assert.equal(severalQuestions("Claude needs your permission to use Bash"), false);
  assert.equal(severalQuestions(null), false);
});
