import { describe, expect, it } from "vitest";
import { readFileSync } from "node:fs";
import { redact, redactValue } from "../src/redact.js";

describe("redact", () => {
  it.each([
    ["sk-ant-api03-" + "a".repeat(40)],
    ["sk-proj-" + "b".repeat(30)],
    ["ghp_" + "c".repeat(36)],
    ["github_pat_" + "d".repeat(50)],
    ["AKIA" + "ABCDEFGHIJ123456"],
    ["eyJhbGciOi.eyJzdWIiOi.abcdefghijklmnop"],
    ["xoxb-1234567890-abc"],
    ["AIza" + "e".repeat(35)],
    ["sk_live_" + "f".repeat(20)],
  ])("masks the token %s", (token) => {
    expect(redact(`before ${token} after`)).toBe("before *** after");
  });

  it("keeps the name before an assigned value", () => {
    expect(redact("API_KEY=abcdefghijklmnopqrstuv")).toBe("API_KEY=***");
    expect(redact('"password": "abcdefghijklmnopqr"')).toBe('"password": "***"');
    expect(redact("Authorization: Bearer abcdefghijklmnopqrstuvwx")).toBe("Authorization: Bearer ***");
  });

  it("masks a long run holding a digit", () => {
    expect(redact("blob " + "a1".repeat(20))).toBe("blob ***");
  });

  it("leaves ordinary text alone", () => {
    const text = "ChatHost started on node v24 for ryan@example.com in D:\\Projects\\MindAttic";
    expect(redact(text)).toBe(text);
  });

  it("redacts every string inside a value", () => {
    const value = redactValue({ a: ["token=abcdefghijklmnopqrstuv"], n: 3, e: new Error("ghp_" + "c".repeat(36)) });
    expect(value).toMatchObject({ a: ["token=***"], n: 3, e: { message: "***" } });
  });
});

// M.ORCH-T3716: the shared corpus OrchestratorLog's test reads too; ChatHost's sink writes only what redact returns.
interface CorpusCase { name: string; prefix: string; unit: string; count: number; line: string }
const corpus = (
  JSON.parse(readFileSync(new URL("../../../tests/redaction-corpus.json", import.meta.url), "utf8")) as { cases: CorpusCase[] }
).cases;

describe("the redaction corpus", () => {
  it.each(corpus.map((c) => [c.name, c] as const))("keeps %s out of the log", (_name, c) => {
    const secret = c.prefix + c.unit.repeat(c.count);
    const line = c.line.replace("{secret}", secret);
    expect(redact(line)).not.toContain(secret);
    expect(JSON.stringify(redactValue({ line, list: [line], error: new Error(line) }))).not.toContain(secret);
  });
});
