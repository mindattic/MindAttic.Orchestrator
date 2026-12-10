// The bar under the chat composer (M.ORCH-T3676): Shift+Tab's mode order, the pickers' calls (Bypass only after a
// confirm, never by a key), and the turn and session cost and token formatting. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { ChatPermissionMode } from "../src/shared/chat-contract.ts";
import {
  folderName,
  formatCost,
  formatTokens,
  formatTotals,
  lastTurnTotals,
  loginLabel,
  modelOptions,
  modeUnavailable,
  nextMode,
  pickMode,
  pickModel,
  sessionTotals,
  type FooterCalls,
} from "../src/renderer/chat/composer/footer.ts";
import { composerKeyAction, type ComposerKey } from "../src/renderer/chat/composer/keys.ts";
import type { TranscriptItem } from "../src/renderer/chat/model/transcript.ts";

function recorder(): FooterCalls & { readonly calls: string[] } {
  const calls: string[] = [];
  return {
    calls,
    setMode({ chatId, mode }) {
      calls.push(`mode ${chatId} ${mode}`);
      return Promise.resolve({ permissionMode: mode });
    },
    setModel({ chatId, model }) {
      calls.push(`model ${chatId} ${model}`);
      return Promise.resolve({});
    },
  };
}

function footer(turnId: string, costUsd: number, input: number, output: number, cacheRead = 0): TranscriptItem {
  return {
    kind: "footer",
    key: `f:${turnId}`,
    turnId,
    costUsd,
    durationMs: 1000,
    usage: { input, output, cacheRead, cacheCreation: 0 },
    stopReason: "end_turn",
  };
}

function key(name: string, extra: Partial<ComposerKey> = {}): ComposerKey {
  return { key: name, shiftKey: false, ctrlKey: false, altKey: false, metaKey: false, isComposing: false, ...extra };
}

void test("Shift+Tab cycles Default, Accept edits, Plan and back to Default", () => {
  assert.equal(nextMode("default"), "acceptEdits");
  assert.equal(nextMode("acceptEdits"), "plan");
  assert.equal(nextMode("plan"), "default");
});

void test("Shift+Tab never reaches Bypass and leaves it, or an unknown mode, for Default", () => {
  let mode: ChatPermissionMode = "default";
  for (let i = 0; i < 6; i++) {
    mode = nextMode(mode);
    assert.notEqual(mode, "bypassPermissions");
  }
  assert.equal(nextMode("bypassPermissions"), "default");
  assert.equal(nextMode("dontAsk"), "default");
  assert.equal(nextMode(null), "acceptEdits");
});

void test("Shift+Tab in the composer cycles the mode; plain Tab and a disconnected composer don't", () => {
  const state = { draft: "", running: false, disabledReason: null, lastMessage: null };
  assert.equal(composerKeyAction(key("Tab", { shiftKey: true }), state), "cycleMode");
  assert.equal(composerKeyAction(key("Tab"), state), "default");
  assert.equal(composerKeyAction(key("Tab", { shiftKey: true, ctrlKey: true }), state), "default");
  assert.equal(composerKeyAction(key("Tab", { shiftKey: true }), { ...state, disabledReason: "ChatHost is not running" }), "default");
});

void test("picking a mode calls setMode once with the chat and mode", async () => {
  const calls = recorder();
  assert.equal(await pickMode(calls, "c1", "default", "plan", () => Promise.resolve(true)), true);
  assert.deepEqual(calls.calls, ["mode c1 plan"]);
});

void test("picking the mode already in effect calls nothing", async () => {
  const calls = recorder();
  assert.equal(await pickMode(calls, "c1", "plan", "plan", () => Promise.resolve(true)), false);
  assert.equal(await pickMode(calls, "c1", null, "default", () => Promise.resolve(true)), false);
  assert.deepEqual(calls.calls, []);
});

void test("Bypass asks first and is not set when the person declines", async () => {
  const calls = recorder();
  let asked = 0;
  const decline = () => {
    asked++;
    return Promise.resolve(false);
  };
  assert.equal(await pickMode(calls, "c1", "default", "bypassPermissions", decline), false);
  assert.equal(asked, 1);
  assert.deepEqual(calls.calls, []);
  assert.equal(await pickMode(calls, "c1", "default", "bypassPermissions", () => Promise.resolve(true)), true);
  assert.deepEqual(calls.calls, ["mode c1 bypassPermissions"]);
});

void test("other modes don't ask", async () => {
  const calls = recorder();
  const never = () => Promise.reject(new Error("asked"));
  await pickMode(calls, "c1", "default", "acceptEdits", never);
  assert.deepEqual(calls.calls, ["mode c1 acceptEdits"]);
});

void test("Bypass can't be picked while a turn runs, as ChatHost refuses it then", () => {
  assert.ok(modeUnavailable("bypassPermissions", true));
  assert.equal(modeUnavailable("bypassPermissions", false), undefined);
  assert.equal(modeUnavailable("plan", true), undefined);
});

void test("picking a model calls setModel unless it is the one in use", async () => {
  const calls = recorder();
  assert.equal(await pickModel(calls, "c1", "sonnet", "opus"), true);
  assert.equal(await pickModel(calls, "c1", "opus", "opus"), false);
  assert.deepEqual(calls.calls, ["model c1 opus"]);
});

void test("the model list keeps the model in use when ChatHost's list doesn't name it", () => {
  const models = [{ value: "opus", displayName: "Opus", description: "Most capable" }];
  assert.deepEqual(
    modelOptions(models, "claude-x").map((o) => o.value),
    ["claude-x", "opus"],
  );
  assert.deepEqual(
    modelOptions(models, "opus").map((o) => o.value),
    ["opus"],
  );
  assert.deepEqual(modelOptions([], null), []);
});

void test("cost: two places at zero and from a dollar, three under a dollar, four under a cent", () => {
  assert.equal(formatCost(0), "$0.00");
  assert.equal(formatCost(0.0042), "$0.0042");
  assert.equal(formatCost(0.1234), "$0.123");
  assert.equal(formatCost(12.345), "$12.35");
});

void test("tokens: exact under a thousand, then k and M", () => {
  assert.equal(formatTokens(0), "0");
  assert.equal(formatTokens(999), "999");
  assert.equal(formatTokens(1000), "1k");
  assert.equal(formatTokens(1234), "1.2k");
  assert.equal(formatTokens(45_600), "46k");
  assert.equal(formatTokens(2_500_000), "2.5M");
  assert.equal(formatTokens(12_000_000), "12M");
});

void test("the last turn and the session add up the footers", () => {
  const items: TranscriptItem[] = [
    { kind: "user", key: "u:1", messageId: "m1", text: "hi" },
    footer("t1", 0.01, 1000, 200, 500),
    { kind: "notice", key: "n:1", tone: "info", text: "x" },
    footer("t2", 0.02, 2000, 300),
  ];
  assert.deepEqual(lastTurnTotals(items), { costUsd: 0.02, usage: { input: 2000, output: 300, cacheRead: 0, cacheCreation: 0 } });
  const session = sessionTotals(items);
  assert.ok(Math.abs(session.costUsd - 0.03) < 1e-9);
  assert.deepEqual(session.usage, { input: 3000, output: 500, cacheRead: 500, cacheCreation: 0 });
  assert.equal(lastTurnTotals([]), null);
  assert.deepEqual(sessionTotals([]), { costUsd: 0, usage: { input: 0, output: 0, cacheRead: 0, cacheCreation: 0 } });
});

void test("totals read cost, tokens in and out, and cached reads only when there were any", () => {
  assert.equal(
    formatTotals({ costUsd: 0.012, usage: { input: 1200, output: 340, cacheRead: 0, cacheCreation: 0 } }),
    "$0.012 \u00b7 1.2k in \u00b7 340 out",
  );
  assert.equal(
    formatTotals({ costUsd: 1.5, usage: { input: 100, output: 20, cacheRead: 5000, cacheCreation: 50 } }),
    "$1.50 \u00b7 150 in \u00b7 20 out \u00b7 5k cached",
  );
});

void test("the login and folder labels", () => {
  assert.equal(loginLabel(""), "Global login");
  assert.equal(loginLabel("a@b.com"), "a@b.com");
  assert.equal(folderName("D:\\Projects\\Repo"), "Repo");
  assert.equal(folderName("/home/me/repo/"), "repo");
});
