import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { pickLogin } from "../src/logins.js";

// M.ORCH-T5505: which login a new CliLite runs on. os.homedir() reads USERPROFILE on Windows and HOME elsewhere, so the test
// points both at a scratch home holding a .claude-accounts folder.

let home: string;
const saved = { USERPROFILE: process.env.USERPROFILE, HOME: process.env.HOME, CLAUDE_CONFIG_DIR: process.env.CLAUDE_CONFIG_DIR };

function account(email: string, signedIn: boolean): void {
  const dir = path.join(home, ".claude-accounts", email);
  mkdirSync(dir, { recursive: true });
  if (signedIn) writeFileSync(path.join(dir, ".credentials.json"), "{}");
}

beforeEach(() => {
  home = mkdtempSync(path.join(os.tmpdir(), "clilite-home-"));
  process.env.USERPROFILE = home;
  process.env.HOME = home;
  delete process.env.CLAUDE_CONFIG_DIR;
  account("amy@example.com", true);
  account("jordan@example.com", true);
  account("ultra@example.com", true);
  account("gone@example.com", false);
});

afterEach(() => {
  for (const [key, value] of Object.entries(saved)) {
    if (value === undefined) delete process.env[key];
    else process.env[key] = value;
  }
  rmSync(home, { recursive: true, force: true });
});

describe("pickLogin", () => {
  it("takes an email or the part before its @", () => {
    expect(pickLogin("jordan@example.com")).toBe("jordan@example.com");
    expect(pickLogin("ULTRA")).toBe("ultra@example.com");
  });

  it("defaults to this terminal's own signed-in login", () => {
    process.env.CLAUDE_CONFIG_DIR = path.join(home, ".claude-accounts", "ultra@example.com");
    expect(pickLogin(undefined)).toBe("ultra@example.com");
  });

  it("falls back to the first signed-in login", () => {
    process.env.CLAUDE_CONFIG_DIR = path.join(home, ".claude-accounts", "gone@example.com");
    expect(pickLogin(undefined)).toBe("amy@example.com");
  });

  it("refuses a name no login matches", () => {
    expect(() => pickLogin("nobody")).toThrow(/No login matches "nobody"/);
  });
});
