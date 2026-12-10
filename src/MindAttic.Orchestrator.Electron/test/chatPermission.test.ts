// Permission cards (M.ORCH-T3671): the buttons send chat.permission.respond with the right decision, keys 1/2/3 answer
// only the focused waiting card, and a resolved card answers nothing. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { ChatPermissionRespondParams } from "../src/shared/chat-contract.ts";
import {
  allowAlwaysLabel,
  answerPermission,
  askTakesFocus,
  permissionKeyDecision,
  permissionRuleName,
  type AskKey,
  type PermissionKeyState,
} from "../src/renderer/chat/asks/permission.ts";
import { buildTranscript } from "../src/renderer/chat/model/transcript.ts";

const key = (k: string, more: Partial<AskKey> = {}): AskKey => ({ key: k, ctrlKey: false, altKey: false, metaKey: false, fromTextField: false, ...more });
const waiting: PermissionKeyState = { resolved: false, busy: false, allowAlways: true, armed: true };

void test("each button sends chat.permission.respond with its decision; a deny carries the message when there is one", async () => {
  const sent: ChatPermissionRespondParams[] = [];
  const respond = (params: ChatPermissionRespondParams) => {
    sent.push(params);
    return Promise.resolve({});
  };
  await answerPermission(respond, "c1", "p1", "allow", "ignored");
  await answerPermission(respond, "c1", "p1", "allowAlways");
  await answerPermission(respond, "c1", "p1", "deny", "  use pnpm  ");
  await answerPermission(respond, "c1", "p1", "deny", "   ");
  assert.deepEqual(sent, [
    { chatId: "c1", requestId: "p1", decision: "allow" },
    { chatId: "c1", requestId: "p1", decision: "allowAlways" },
    { chatId: "c1", requestId: "p1", decision: "deny", message: "use pnpm" },
    { chatId: "c1", requestId: "p1", decision: "deny" },
  ]);
});

void test("keys 1, 2 and 3 allow, allow always and deny", () => {
  assert.equal(permissionKeyDecision(key("1"), waiting), "allow");
  assert.equal(permissionKeyDecision(key("2"), waiting), "allowAlways");
  assert.equal(permissionKeyDecision(key("3"), waiting), "deny");
  assert.equal(permissionKeyDecision(key("4"), waiting), null);
  assert.equal(permissionKeyDecision(key("Enter"), waiting), null);
});

void test("keys answer nothing while typing, with a modifier, before the card is armed, or without a rule to keep", () => {
  assert.equal(permissionKeyDecision(key("1", { fromTextField: true }), waiting), null);
  assert.equal(permissionKeyDecision(key("1", { ctrlKey: true }), waiting), null);
  assert.equal(permissionKeyDecision(key("1"), { ...waiting, armed: false }), null);
  assert.equal(permissionKeyDecision(key("1"), { ...waiting, busy: true }), null);
  assert.equal(permissionKeyDecision(key("2"), { ...waiting, allowAlways: false }), null);
  assert.equal(permissionKeyDecision(key("1"), { ...waiting, allowAlways: false }), "allow");
});

void test("a resolved card answers no key", () => {
  for (const k of ["1", "2", "3"]) assert.equal(permissionKeyDecision(key(k), { ...waiting, resolved: true }), null);
});

void test("a card takes focus unless the person is typing in a text field", () => {
  assert.equal(askTakesFocus(null), true);
  assert.equal(askTakesFocus({ editable: false, text: "" }), true);
  assert.equal(askTakesFocus({ editable: true, text: "" }), true);
  assert.equal(askTakesFocus({ editable: true, text: "half a sentence" }), false);
});

void test("Allow always names the rule ChatHost's suggestions keep", () => {
  const bash = [{ type: "addRules", rules: [{ toolName: "Bash", ruleContent: "npm test:*" }], behavior: "allow", destination: "session" }];
  assert.equal(permissionRuleName(bash), "Bash(npm test:*) for this session");
  assert.equal(allowAlwaysLabel(bash), "Allow always: Bash(npm test:*) for this session");
  assert.equal(
    permissionRuleName([
      { type: "setMode", mode: "acceptEdits", destination: "session" },
      { type: "addDirectories", directories: ["D:/src"], destination: "localSettings" },
    ]),
    "acceptEdits mode for this session; access to D:/src in this project's local settings",
  );
  assert.equal(permissionRuleName([{ type: "addRules", rules: [{ toolName: "Edit" }], behavior: "allow" }]), "Edit");
  assert.equal(allowAlwaysLabel([null, 3, { type: "unknown" }]), "Allow always");
});

void test("permission.resolved from any page keeps the decision on the card", () => {
  const events = [
    { kind: "turn.start", seq: 1, at: 1, turnId: "t1", userMessageId: null },
    {
      kind: "permission.request",
      seq: 2,
      at: 2,
      requestId: "p1",
      toolUseId: "u1",
      toolName: "Bash",
      input: { command: "ls" },
      suggestions: [],
      title: null,
      description: null,
      allowAlways: false,
    },
    { kind: "permission.resolved", seq: 3, at: 3, requestId: "p1", decision: "deny" },
  ] as unknown as Parameters<typeof buildTranscript>[0];
  const t = buildTranscript(events);
  const turn = t.items.find((i) => i.kind === "assistant");
  assert.ok(turn?.kind === "assistant");
  const block = turn.blocks.find((b) => b.type === "permission");
  assert.equal(block?.type === "permission" ? block.decision : undefined, "deny");
  assert.equal(block?.type === "permission" ? block.allowAlways : undefined, false);
});
