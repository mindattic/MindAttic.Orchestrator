// What Arrange and Tile lay out: this machine's terminal CLIs only, in the sidebar's order. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { terminalTabsOf } from "../src/renderer/sidebar/LoginMenu.tsx";
import type { SidebarMachine } from "../src/renderer/sidebar/sidebarNodes.ts";

const cli = (tabId: string, kind: string) => ({ tabId, title: tabId, kind });
const login = (email: string, clis: ReturnType<typeof cli>[]) => ({ email, clis });
const machine = (isThis: boolean, logins: ReturnType<typeof login>[]) => ({ isThis, logins }) as unknown as SidebarMachine;

const machines = [
  machine(true, [
    login("e@x", [cli("t1", "terminal"), cli("chat1", "chat"), cli("t2", "terminal")]),
    login("J@x", [cli("chat2", "chat"), cli("t3", "terminal")]),
  ]),
  machine(false, [login("p@x", [cli("peer1", "terminal"), cli("chat3", "chat")])]),
];

void test("tiling takes this machine's terminals in the sidebar's order, and leaves chats out", () => {
  assert.deepEqual(terminalTabsOf(machines), ["t1", "t2", "t3"]);
});

void test("tiling one login takes its terminals alone, its email matched without case", () => {
  assert.deepEqual(terminalTabsOf(machines, "j@X"), ["t3"]);
  assert.deepEqual(terminalTabsOf(machines, "e@x"), ["t1", "t2"]);
  assert.deepEqual(terminalTabsOf(machines, "nobody@x"), []);
  assert.deepEqual(terminalTabsOf(undefined), []);
});
