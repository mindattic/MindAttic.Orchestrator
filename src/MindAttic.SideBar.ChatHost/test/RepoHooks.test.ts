// The open-chats file a repo's Hub reads (M.ORCH-T5513). Run only when the owner asks: npm test.
import { mkdtempSync, readFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { describe, expect, it } from "vitest";
import { openChatsPath, writeOpenChats } from "../src/sessions/RepoHooks.js";

describe("open chats", () => {
  it("live under LOCALAPPDATA's MindAttic\\Orchestrator", () => {
    expect(openChatsPath({ LOCALAPPDATA: "C:/Local" })).toBe(path.join("C:/Local", "MindAttic", "Orchestrator", "open-chats.json"));
  });

  it("are written whole with ChatHost's pid", () => {
    const file = path.join(mkdtempSync(path.join(os.tmpdir(), "openchats-")), "sub", "open-chats.json");
    writeOpenChats([{ chatId: "c1", cwd: "D:/Projects/MindAttic/Prose", provider: null, login: "a@b" }], file);
    const read = JSON.parse(readFileSync(file, "utf8")) as { pid: number; chats: { chatId: string }[] };
    expect(read.pid).toBe(process.pid);
    expect(read.chats.map((c) => c.chatId)).toEqual(["c1"]);
  });
});
