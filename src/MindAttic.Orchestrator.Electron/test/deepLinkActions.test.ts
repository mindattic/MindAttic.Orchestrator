// orchestrator:// link forms (M.ORCH-T3750): every form parses, every other form is refused. Run only when the owner
// asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { parseDeepLink } from "../src/shared/deeplink.ts";

void test("page links open their route", () => {
  assert.deepEqual(parseDeepLink("orchestrator://login/someone%40example.com"), {
    kind: "route",
    route: { kind: "login", email: "someone@example.com" },
  });
  assert.deepEqual(parseDeepLink("/cli/a1b2"), { kind: "route", route: { kind: "cli", tabId: "a1b2" } });
  assert.deepEqual(parseDeepLink("/panel/inbox"), { kind: "route", route: { kind: "panel", name: "inbox" } });
  assert.deepEqual(parseDeepLink("orchestrator://code/cli/a1b2"), {
    kind: "route",
    route: { kind: "cli", tabId: "a1b2" },
  });
});

void test("the Tickets and Flow areas open from their links (M.ORCH-T3869)", () => {
  assert.deepEqual(parseDeepLink("orchestrator://tickets/m.orch-t3869"), {
    kind: "route",
    route: { kind: "tickets", id: "M.ORCH-T3869" },
  });
  assert.deepEqual(parseDeepLink("orchestrator://tickets"), { kind: "route", route: { kind: "tickets" } });
  assert.deepEqual(parseDeepLink("orchestrator://flow"), { kind: "route", route: { kind: "flow" } });
  assert.equal(parseDeepLink("/tickets/not-a-ticket"), undefined);
  assert.equal(parseDeepLink("/flow/x"), undefined);
});

void test("ticket links take a ticket id, upper-cased", () => {
  assert.deepEqual(parseDeepLink("orchestrator://ticket/m.orch-t3750"), { kind: "ticket", id: "M.ORCH-T3750" });
  assert.deepEqual(parseDeepLink("/ticket/UR-T62"), { kind: "ticket", id: "UR-T62" });
  assert.equal(parseDeepLink("/ticket/not-a-ticket"), undefined);
  assert.equal(parseDeepLink("/ticket/M.ORCH-T1/extra"), undefined);
  assert.equal(parseDeepLink("/ticket/--root%20x"), undefined);
});

void test("command links take a command id", () => {
  assert.deepEqual(parseDeepLink("orchestrator://command/orchestrator.panel.inbox"), {
    kind: "command",
    id: "orchestrator.panel.inbox",
  });
  assert.equal(parseDeepLink("/command/"), undefined);
  assert.equal(parseDeepLink("/command/a%20b"), undefined);
});

void test("open-file links take a whole path, in the path or the query", () => {
  assert.deepEqual(parseDeepLink("orchestrator://open-file/C:/Projects/notes.md"), {
    kind: "openFile",
    path: "C:/Projects/notes.md",
  });
  assert.deepEqual(parseDeepLink("orchestrator://open-file?path=C%3A%5CProjects%5Cnotes.md"), {
    kind: "openFile",
    path: String.raw`C:\Projects\notes.md`,
  });
  assert.deepEqual(parseDeepLink("/open-file", { path: String.raw`\\server\share\a.txt` }), {
    kind: "openFile",
    path: String.raw`\\server\share\a.txt`,
  });
  assert.equal(parseDeepLink("/open-file/relative/a.txt"), undefined);
  assert.equal(parseDeepLink("/open-file"), undefined);
});

void test("unknown forms are refused", () => {
  for (const link of [
    "orchestrator://",
    "orchestrator://nope/x",
    "/settings",
    "/login",
    "/cli/a/b",
    "/code",
    "/code/nope/x",
    "https://x/cli/a",
    "javascript:alert(1)",
  ]) {
    assert.equal(parseDeepLink(link), undefined, link);
  }
});
