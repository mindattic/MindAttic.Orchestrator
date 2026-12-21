import { describe, expect, it } from "vitest";
import { cliLiteParkMs, cliLiteParkSecondsEnvVar } from "../src/sessions/LiteGate.js";

// M.ORCH-T5503: how long a CliLite chat sits idle after a turn before its claude.exe is ended.
describe("cliLiteParkMs", () => {
  it("defaults to 10 seconds", () => {
    expect(cliLiteParkMs({})).toBe(10_000);
  });

  it("reads the setting in seconds", () => {
    expect(cliLiteParkMs({ [cliLiteParkSecondsEnvVar]: "3" })).toBe(3_000);
  });

  it("takes 0 as off", () => {
    expect(cliLiteParkMs({ [cliLiteParkSecondsEnvVar]: "0" })).toBe(0);
  });

  it("falls back to the default on a value that is not a whole number of seconds", () => {
    expect(cliLiteParkMs({ [cliLiteParkSecondsEnvVar]: "-5" })).toBe(10_000);
    expect(cliLiteParkMs({ [cliLiteParkSecondsEnvVar]: "soon" })).toBe(10_000);
  });
});
