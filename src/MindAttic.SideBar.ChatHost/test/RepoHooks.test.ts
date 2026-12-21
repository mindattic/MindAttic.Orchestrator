// A CliLite's repo services (M.ORCH-T5513): which project SessionStart hooks ChatHost runs as a CliLite opens, the hook
// timeout setting, and the open-chats file a repo's Hub reads. Run only when the owner asks: npm test.
import { mkdtempSync, readFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { describe, expect, it } from "vitest";
import {
  openChatsPath,
  projectSessionStartCommands,
  repoHookTimeoutEnvVar,
  repoHookTimeoutMs,
  runSessionStartHooks,
  writeOpenChats,
} from "../src/sessions/RepoHooks.js";

const settings = (hooks: unknown) => JSON.stringify({ hooks: { SessionStart: hooks } });

describe("projectSessionStartCommands", () => {
  it("reads every command hook of the project's and the local settings, in order", () => {
    const files: Record<string, string> = {
      [path.join("D:/r", ".claude/settings.json")]: settings([{ hooks: [{ type: "command", command: "start-hub.ps1" }] }]),
      [path.join("D:/r", ".claude/settings.local.json")]: settings([{ matcher: "*", hooks: [{ command: "local.ps1" }] }]),
    };
    expect(projectSessionStartCommands("D:/r", (f) => files[f])).toEqual(["start-hub.ps1", "local.ps1"]);
  });

  it("keeps only groups whose matcher takes startup", () => {
    const text = settings([
      { matcher: "startup", hooks: [{ type: "command", command: "a" }] },
      { matcher: "resume|compact", hooks: [{ type: "command", command: "b" }] },
      { matcher: "startup|resume", hooks: [{ type: "command", command: "c" }] },
      { matcher: "", hooks: [{ type: "command", command: "d" }] },
    ]);
    expect(projectSessionStartCommands("D:/r", (f) => (f.endsWith("settings.json") ? text : undefined))).toEqual(["a", "c", "d"]);
  });

  it("skips missing or broken files and hooks that aren't commands", () => {
    const text = settings([{ hooks: [{ type: "prompt", prompt: "x" }, { type: "command", command: "  " }, { type: "command", command: "ok" }] }]);
    expect(projectSessionStartCommands("D:/r", (f) => (f.endsWith("local.json") ? "{ not json" : text))).toEqual(["ok"]);
    expect(projectSessionStartCommands("D:/r", () => undefined)).toEqual([]);
    expect(projectSessionStartCommands("D:/r", () => JSON.stringify({ hooks: { Stop: [] } }))).toEqual([]);
  });
});

describe("repoHookTimeoutMs", () => {
  it("defaults to 120 s", () => {
    expect(repoHookTimeoutMs({})).toBe(120_000);
  });

  it("takes a whole number of seconds from the setting, else the default", () => {
    expect(repoHookTimeoutMs({ [repoHookTimeoutEnvVar]: "30" })).toBe(30_000);
    expect(repoHookTimeoutMs({ [repoHookTimeoutEnvVar]: "0" })).toBe(120_000);
    expect(repoHookTimeoutMs({ [repoHookTimeoutEnvVar]: "soon" })).toBe(120_000);
  });
});

describe("open chats", () => {
  it("live under LOCALAPPDATA's MindAttic\\Orchestrator", () => {
    expect(openChatsPath({ LOCALAPPDATA: "C:/Local" })).toBe(path.join("C:/Local", "MindAttic", "Orchestrator", "open-chats.json"));
  });

  it("are written whole with ChatHost's pid", () => {
    const file = path.join(mkdtempSync(path.join(os.tmpdir(), "openchats-")), "sub", "open-chats.json");
    writeOpenChats([{ chatId: "c1", cwd: "D:/Projects/MindAttic/Prose", provider: "Lite", login: "a@b" }], file);
    const read = JSON.parse(readFileSync(file, "utf8")) as { pid: number; chats: { chatId: string }[] };
    expect(read.pid).toBe(process.pid);
    expect(read.chats.map((c) => c.chatId)).toEqual(["c1"]);
  });
});

describe("runSessionStartHooks", () => {
  it("runs each command in the repo with the SessionStart input and answers its exit code", async () => {
    const cwd = mkdtempSync(path.join(os.tmpdir(), "hooks-"));
    const node = JSON.stringify(process.execPath);
    const reads = `${node} -e "let s='';process.stdin.on('data',d=>s+=d).on('end',()=>process.exit(JSON.parse(s).hook_event_name==='SessionStart'?3:4))"`;
    const codes = await runSessionStartHooks([reads, `${node} -e "process.exit(0)"`], cwd, "chat-1", process.env, 20_000);
    expect(codes).toEqual([3, 0]);
  });

  it("stops waiting for a hook that runs past the timeout", async () => {
    const node = JSON.stringify(process.execPath);
    const codes = await runSessionStartHooks([`${node} -e "setTimeout(()=>{},5000)"`], os.tmpdir(), "chat-2", process.env, 200);
    expect(codes).toEqual([null]);
  });
});
