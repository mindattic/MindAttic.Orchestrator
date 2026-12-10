// How Main finds or starts ChatHost (M.ORCH-T4680). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { resolve } from "node:path";
import { test } from "node:test";
import { chatHostLaunches, type DiscoveryChecks, liveChatHost, pickChatHostLaunch } from "../src/shared/chatHost.ts";

const hashOf = (token: string): string => `hash:${token}`;

function checks(alive: readonly number[] = [42]): DiscoveryChecks {
  return {
    isDiscoveryFile: (value) => typeof value === "object" && value !== null && "port" in value,
    isProcessAlive: (pid) => alive.includes(pid),
    isProtocolInRange: (min, max) => min <= 1 && 1 <= max,
    tokenHash: hashOf,
    hashesEqual: (a, b) => a === b,
  };
}

const discovery = (overrides: Record<string, unknown> = {}): string =>
  JSON.stringify({
    minProtocolVersion: 1,
    protocolVersion: 1,
    pid: 42,
    port: 5150,
    path: "/bridge",
    tokenHash: hashOf("t0k"),
    ...overrides,
  });

void test("a live ChatHost is reused with its port, path and token", () => {
  assert.deepEqual(liveChatHost(discovery(), "t0k", checks()), { port: 5150, path: "/bridge", token: "t0k" });
});

void test("a file with no path is at /bridge", () => {
  assert.equal(liveChatHost(discovery({ path: undefined }), "t0k", checks())?.path, "/bridge");
});

void test("missing files, bad JSON, a dead pid, a protocol outside the range or a wrong token are stale", () => {
  assert.equal(liveChatHost(undefined, "t0k", checks()), undefined);
  assert.equal(liveChatHost(discovery(), undefined, checks()), undefined);
  assert.equal(liveChatHost("{", "t0k", checks()), undefined);
  assert.equal(liveChatHost(discovery(), "t0k", checks([7])), undefined);
  assert.equal(liveChatHost(discovery({ minProtocolVersion: 2, protocolVersion: 3 }), "t0k", checks()), undefined);
  assert.equal(liveChatHost(discovery(), "other", checks()), undefined);
});

const places = {
  exeEnv: undefined,
  appFolder: resolve("/apps/Electron"),
  appPath: resolve("/src/Electron"),
  isPackaged: false,
  resolve,
};

void test("MINDATTIC_CHATHOST_EXE alone is started when set", () => {
  const launches = chatHostLaunches({ ...places, exeEnv: resolve("/x/ChatHost.exe") });
  assert.deepEqual(launches, [{ file: resolve("/x/ChatHost.exe"), command: resolve("/x/ChatHost.exe"), args: [] }]);
});

void test("unpackaged: the installed exe, then the dev exe, then node chathost.cjs", () => {
  const dist = resolve("/src/MindAttic.Orchestrator.ChatHost/dist");
  assert.deepEqual(
    chatHostLaunches(places).map((l) => [l.command, ...l.args]),
    [
      [resolve("/apps/ChatHost/MindAttic.Orchestrator.ChatHost.exe")],
      [resolve(dist, "MindAttic.Orchestrator.ChatHost.exe")],
      ["node", resolve(dist, "chathost.cjs")],
    ],
  );
});

void test("packaged: only the installed exe", () => {
  assert.equal(chatHostLaunches({ ...places, isPackaged: true }).length, 1);
});

void test("the first launch whose file exists is spawned, none when nothing exists", () => {
  const launches = chatHostLaunches(places);
  const script = resolve("/src/MindAttic.Orchestrator.ChatHost/dist/chathost.cjs");
  assert.equal(pickChatHostLaunch(launches, (file) => file === script)?.command, "node");
  assert.equal(
    pickChatHostLaunch(launches, () => false),
    undefined,
  );
});
