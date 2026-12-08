import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** Core's unattended slice: each login's state, cutoffs, allowance and CLIs; the API key is never listed. */
export type UnattendedSlice = StateOf<typeof contract, "unattended">;
export type UnattendedLogin = UnattendedSlice["logins"][number];
export type UnattendedCli = UnattendedLogin["clis"][number];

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
