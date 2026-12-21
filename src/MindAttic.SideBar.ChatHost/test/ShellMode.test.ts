// Bash mode in a CliLite (M.ORCH-T5515): the shell a `!` command runs in, its timeout setting, and running it.
// Run only when the owner asks: npm test.
import { describe, expect, it } from "vitest";
import { runShell, shellFor, shellTimeoutEnvVar, shellTimeoutMs } from "../src/sessions/ShellMode.js";

describe("shellFor", () => {
  it("uses Git Bash on Windows, as Claude Code does", () => {
    expect(shellFor({ CLAUDE_CODE_GIT_BASH_PATH: "D:/git/bash.exe" }, (f) => f === "D:/git/bash.exe", "win32")).toBe("D:/git/bash.exe");
    expect(shellFor({ ProgramFiles: "C:\\Program Files" }, (f) => f === "C:\\Program Files\\Git\\bin\\bash.exe", "win32")).toBe(
      "C:\\Program Files\\Git\\bin\\bash.exe",
    );
  });

  it("falls back to the system shell without Git Bash, and elsewhere", () => {
    expect(shellFor({}, () => false, "win32")).toBe(true);
    expect(shellFor({}, () => true, "linux")).toBe(true);
  });
});

describe("shellTimeoutMs", () => {
  it("defaults to two minutes and takes whole seconds from the setting", () => {
    expect(shellTimeoutMs({})).toBe(120_000);
    expect(shellTimeoutMs({ [shellTimeoutEnvVar]: "5" })).toBe(5_000);
    expect(shellTimeoutMs({ [shellTimeoutEnvVar]: "x" })).toBe(120_000);
  });
});

describe("runShell", () => {
  const node = JSON.stringify(process.execPath);

  it("answers the command's output and exit code", async () => {
    const result = await runShell(`${node} -e "console.log('out');console.error('err');process.exit(3)"`, process.cwd(), process.env);
    expect(result.stdout.trim()).toBe("out");
    expect(result.stderr.trim()).toBe("err");
    expect(result.code).toBe(3);
    expect(result.timedOut).toBe(false);
  });

  it("stops a command that runs too long", async () => {
    const result = await runShell(`${node} -e "setTimeout(()=>{},5000)"`, process.cwd(), process.env, 200);
    expect(result).toMatchObject({ code: null, timedOut: true });
  });
});
