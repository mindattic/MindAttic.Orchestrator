import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { afterEach, describe, expect, it } from "vitest";
import { checks, endedCleanly, fixtureTestPasses, formatReport, makeFixture, missing, namesDiscount, requiredCommands, type TurnResult } from "../src/parity.js";

// M.ORCH-T5505: the parts of `clilite --verify` that need no ChatHost: the fixture, the judges and the report.

const roots: string[] = [];
const scratch = (): string => {
  const dir = mkdtempSync(path.join(os.tmpdir(), "clilite-test-"));
  roots.push(dir);
  return dir;
};
afterEach(() => {
  for (const dir of roots.splice(0)) rmSync(dir, { recursive: true, force: true });
});

const turn = (stopReason: string): TurnResult => ({ text: "", tools: [], stopReason, durationMs: 1, allowed: 0 });

describe("missing", () => {
  it("answers the required names the session lacks, ignoring case and plugin prefixes", () => {
    expect(missing(["Read", "goal", "frontend-design"], ["read", "GOAL", "frontend-design:frontend-design"])).toEqual([]);
    expect(missing(["allocate", "pacing"], ["pacing"])).toEqual(["allocate"]);
  });
});

describe("makeFixture", () => {
  it("writes a repo whose test fails until the bug is fixed", () => {
    const fixture = makeFixture(scratch());
    expect(fixtureTestPasses(fixture)).toBe(false);
    const cart = path.join(fixture.dir, "cart.js");
    writeFileSync(cart, readFileSync(cart, "utf8").replace("let i = 1;", "let i = 0;"));
    expect(fixtureTestPasses(fixture)).toBe(true);
  });

  it("puts the secret in notes.md and the gold discount in the code", () => {
    const fixture = makeFixture(scratch());
    expect(readFileSync(path.join(fixture.dir, "notes.md"), "utf8")).toContain(fixture.secret);
    expect(readFileSync(path.join(fixture.dir, "tiers.js"), "utf8")).toContain(`gold: ${String(fixture.discountAnswer.percent)}`);
    expect(readFileSync(path.join(fixture.dir, fixture.discountAnswer.file), "utf8")).toContain(`function ${fixture.discountAnswer.fn}(`);
  });
});

describe("namesDiscount", () => {
  const answer = { file: "pricing.js", fn: "applyDiscount", percent: 15 };
  it("needs the file, the function and the percent", () => {
    expect(namesDiscount("It's `applyDiscount` in pricing.js; gold gets 15%.", answer)).toBe(true);
    expect(namesDiscount("pricing.js, applyDiscount, 15 percent", answer)).toBe(true);
    expect(namesDiscount("pricing.js, applyDiscount, 10%", answer)).toBe(false);
    expect(namesDiscount("tiers.js says gold is 15%", answer)).toBe(false);
    expect(namesDiscount("applyDiscount gives 115%", answer)).toBe(false);
  });
});

describe("endedCleanly", () => {
  it("is false for a timeout or an error", () => {
    expect(endedCleanly(turn("end_turn"))).toBe(true);
    expect(endedCleanly(turn("timeout"))).toBe(false);
    expect(endedCleanly(turn("error: boom"))).toBe(false);
  });
});

describe("formatReport", () => {
  it("lists each check and the total passed", () => {
    const report = formatReport([
      { name: "tools", pass: true, detail: "33 tools", ms: 10 },
      { name: "fix-code", pass: false, detail: "the test still fails", ms: 61_000 },
    ]);
    expect(report).toMatch(/^PASS {2}tools/m);
    expect(report).toMatch(/^FAIL {2}fix-code\s+61\.0 s {2}the test still fails$/m);
    expect(report).toMatch(/1 of 2 passed$/);
  });
});

describe("checks", () => {
  it("cover the owner's list: tools, commands, MCP, pacing, goal, allocate, the carry across parks, plan mode, subagent, reading and fixing code", () => {
    expect(checks.map((check) => check.name)).toEqual(["tools", "commands", "mcp", "pacing", "goal", "allocate", "carry", "plan-mode", "subagent", "read-code", "fix-code"]);
    for (const name of ["allocate", "pacing", "goal", "commit", "compact", "clear", "quicksave", "crossrepo"]) expect(requiredCommands).toContain(name);
  });
});
