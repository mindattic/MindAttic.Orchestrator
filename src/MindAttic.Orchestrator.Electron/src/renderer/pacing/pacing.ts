import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** Core's unattended slice: each login's state, cutoffs, allowance and CLIs; the API key is never listed. */
export type UnattendedSlice = StateOf<typeof contract, "unattended">;
export type UnattendedLogin = UnattendedSlice["logins"][number];
export type UnattendedCli = UnattendedLogin["clis"][number];
/** The week's pace as the pacer worked it out (M.ORCH-T4796), the same shape on the login card and the unattended login. */
export type WeeklyPace = UnattendedLogin["weeklyPace"];

/** Which window governs the pace, in words. */
export function paceLimitText(limit: WeeklyPace["limit"]): string {
  switch (limit) {
    case "fiveHour":
      return "the 5-hour window governs";
    case "weekly":
      return "the week governs";
    case "both":
      return "both windows govern";
    case "none":
      return "nothing paced";
  }
}

/** "pace line 34%, ending at 90% at the reset", or "no week running" with no line. */
export function paceLineText(pace: Pick<WeeklyPace, "linePercent" | "cutoffPercent">): string {
  if (pace.linePercent === null) return "no week running";
  const end = pace.cutoffPercent === null ? "" : `, ending at ${String(Math.round(pace.cutoffPercent))}% at the reset`;
  return `pace line ${String(Math.round(pace.linePercent))}%${end}`;
}

/** The week's pace in one line: its line and where it ends, which limit governs and the hold it causes, as given. */
export function weeklyPaceText(pace: WeeklyPace): string {
  return [paceLineText(pace), paceLimitText(pace.limit), pace.hold].filter(Boolean).join(" · ");
}

/** "42% of 98%", or "? of 98%" while the usage isn't known. */
export function usageText(used: number | null, cutoffPercent: number): string {
  return `${used === null ? "?" : `${String(Math.round(used))}%`} of ${String(cutoffPercent)}%`;
}

/** What the lock button does for a login: lock it unless it's locked now. */
export function lockAction(login: Pick<UnattendedLogin, "state">): {
  readonly label: string;
  readonly locked: boolean;
} {
  return login.state === "locked" ? { label: "Unlock", locked: false } : { label: "Lock", locked: true };
}

/** What the allowance button does for a login: allow it past its weekly target unless it's allowed now. */
export function allowAction(login: Pick<UnattendedLogin, "allowedPastWeek">): {
  readonly label: string;
  readonly allow: boolean;
} {
  return login.allowedPastWeek ? { label: "Disallow", allow: false } : { label: "Allow past target", allow: true };
}

/** The allowance line: past its weekly target until the reset, or held at its cutoff. */
export function allowanceText(login: Pick<UnattendedLogin, "allowedPastWeek">): string {
  return login.allowedPastWeek ? "Allowed past its weekly target until the reset" : "Stops at its weekly cutoff";
}

/** A CLI's /allocate as its row reads it: off, on for its own repo, or on for the repos it names. */
export function allocateText(cli: Pick<UnattendedCli, "allocate" | "allocateRepos">): string {
  if (!cli.allocate) return "/allocate off";
  return cli.allocateRepos.length ? `/allocate on: ${cli.allocateRepos.join(", ")}` : "/allocate on";
}

/** What a CLI's /allocate button does: off while it's on, else on, as cmd.allocate.set's params for that CLI alone. */
export function allocateAction(cli: Pick<UnattendedCli, "sessionId" | "allocate">): {
  readonly label: string;
  readonly params: { readonly sessionIds: string[]; readonly on: boolean };
} {
  return {
    label: cli.allocate ? "/allocate off" : "/allocate on",
    params: { sessionIds: [cli.sessionId], on: !cli.allocate },
  };
}

/** The master switch's button: Pause all while /allocate is on, else Resume all. */
export function masterAction(allocateOn: boolean): { readonly label: string; readonly pause: boolean } {
  return allocateOn ? { label: "Pause all", pause: true } : { label: "Resume all", pause: false };
}
