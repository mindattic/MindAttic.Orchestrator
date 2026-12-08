// Toasts, notices and waiting-CLI notifications (M.ORCH-T3732). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { deepLinkUrl, parseRoute } from "../src/shared/deeplink.ts";
import {
  canDismiss,
  newlyWaiting,
  noticesText,
  toastDuration,
  toastKindOf,
  toastRoute,
  waitingNotice,
  type TabsSlice,
} from "../src/renderer/notices/toastBridge.ts";

const tabs: TabsSlice = {
  logins: [
    {
      login: "someone@example.com",
      tabs: [
        {
          id: "term-7",
          kind: "terminal",
          title: "Orchestrator",
          status: "asking",
          color: null,
          order: "a",
          node: null,
          provider: null,
          repo: "MindAttic.Orchestrator",
        },
      ],
    },
  ],
  pendingMoves: [],
};

void test("a toast's kind picks its look", () => {
  assert.equal(toastKindOf("over"), "error");
  assert.equal(toastKindOf("waiting"), "warning");
  assert.equal(toastKindOf("quiet"), "success");
  assert.equal(toastKindOf("tickets"), "info");
  assert.equal(toastKindOf("other"), "info");
});

void test("a toast's lifetime in seconds is its duration in ms; none keeps the kit default", () => {
  assert.equal(toastDuration(8), 8000);
  assert.equal(toastDuration(undefined), undefined);
  assert.equal(toastDuration(0), undefined);
});

void test("a toast raised by a tab opens that CLI", () => {
  assert.deepEqual(toastRoute({ tab: "term-7" }), { kind: "cli", tabId: "term-7" });
  assert.equal(toastRoute({}), undefined);
});

void test("only CLIs that started waiting since the last read notify, and the first read none", () => {
  assert.deepEqual(newlyWaiting(undefined, ["a", "b"]), []);
  assert.deepEqual(newlyWaiting(new Set(["a"]), ["a", "b", "c"]), ["b", "c"]);
  assert.deepEqual(newlyWaiting(new Set(["a", "b"]), ["a"]), []);
});

void test("a waiting CLI's notification names its repo and its click opens that CLI", () => {
  const notice = waitingNotice("term-7", tabs);
  assert.equal(notice.title, "MindAttic.Orchestrator is waiting on you");
  assert.equal(notice.body, "someone@example.com");
  const link = deepLinkUrl(notice.route);
  assert.equal(link, "orchestrator://code/cli/term-7");
  assert.deepEqual(parseRoute(link), { kind: "cli", tabId: "term-7" });
});

void test("a waiting CLI with no tab here still opens its route", () => {
  const notice = waitingNotice("gw/9", undefined);
  assert.equal(notice.title, "A CLI is waiting on you");
  assert.deepEqual(parseRoute(deepLinkUrl(notice.route)), { kind: "cli", tabId: "gw/9" });
});

void test("only a notice with an id can be dismissed, and Copy all keeps each detail", () => {
  assert.equal(canDismiss({ id: "" }), false);
  assert.equal(canDismiss({ id: "sql" }), true);
  assert.equal(
    noticesText([
      { text: "A", detail: "why" },
      { text: "B", detail: "" },
    ]),
    "A\nwhy\n\nB",
  );
});
