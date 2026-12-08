import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { afterEach, describe, expect, it } from "vitest";
import { acquire } from "../src/instance.js";

const dirs: string[] = [];
function lockPath(): string {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "chathost-"));
  dirs.push(dir);
  return path.join(dir, "chathost.lock");
}

afterEach(() => {
  for (const dir of dirs.splice(0)) fs.rmSync(dir, { recursive: true, force: true });
});

describe("single instance", () => {
  it("lets a second start see the first one's pid", () => {
    const file = lockPath();
    const first = acquire(file);
    expect("release" in first).toBe(true);
    expect(acquire(file)).toEqual({ heldBy: process.pid });
    if ("release" in first) first.release();
    expect(fs.existsSync(file)).toBe(false);
  });

  it("replaces a lock left by a process that is gone", () => {
    const file = lockPath();
    fs.writeFileSync(file, "999999999");
    const lock = acquire(file);
    expect("release" in lock).toBe(true);
    expect(fs.readFileSync(file, "utf8")).toBe(String(process.pid));
  });
});
