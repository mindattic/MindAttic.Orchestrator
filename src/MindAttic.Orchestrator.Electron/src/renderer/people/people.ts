import type { ParamsOf, StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

export type UsersSlice = StateOf<typeof contract, "users">;
export type UserRow = UsersSlice["users"][number];
export type UserCredentialRow = UsersSlice["credentials"][number];
export type OrgLimitParams = ParamsOf<typeof contract, "cmd.orgs.limit">;

/** The default cutoffs User Settings' Defaults fills in (UsageCutoffs: 98% of the 5-hour window, 90% of the week). */
export const DEFAULT_FIVE_HOUR_PERCENT = 98;
export const DEFAULT_WEEKLY_PERCENT = 90;

/**
 * Says why the login commands' Add login, Sign in and Sign out don't run here yet: they open the login's browser sign-in
 * (and its terminal), which only the WPF dashboard's host does (code 2000 in UiHost).
 */
export const WPF_ONLY_TIP =
  "Runs in the WPF dashboard for now: it opens the login's sign-in in a browser (M.ORCH-T4036)";

/** Core's check for an email (DashboardCommands.Email): something@something, no spaces; undefined when it is one. */
export function emailProblem(email: string): string | undefined {
  const at = email.indexOf("@");
  return email.length > 2 && at > 0 && at < email.length - 1 && !/\s/.test(email)
    ? undefined
    : `Not an email: "${email}".`;
}

/** A cutoff box's text as a percent: undefined when blank (left as it is), else a whole 0 to 100 or a problem. */
export function percentOf(text: string, what: string): { readonly value?: number; readonly problem?: string } {
  const trimmed = text.trim();
  if (trimmed === "") return {};
  const value = Number(trimmed);
  return Number.isFinite(value) && value >= 0 && value <= 100
    ? { value }
    : { problem: `The ${what} cutoff is a percent from 0 to 100.` };
}

/** User Settings' Save as `cmd.orgs.limit` params, or the problem that stops it (as Core's OrgLimit check words them). */
export function limitParams(
  email: string,
  weeklyText: string,
  fiveHourText: string,
): { readonly params?: OrgLimitParams; readonly problem?: string } {
  const emailIssue = emailProblem(email);
  if (emailIssue) return { problem: emailIssue };
  const weekly = percentOf(weeklyText, "weekly");
  const fiveHour = percentOf(fiveHourText, "5-hour");
  const problem = fiveHour.problem ?? weekly.problem;
  if (problem) return { problem };
  if (weekly.value === undefined && fiveHour.value === undefined)
    return { problem: "Give a weekly or 5-hour percentage, or reset." };
  return {
    params: {
      email,
      ...(weekly.value === undefined ? {} : { weeklyPercent: weekly.value }),
      ...(fiveHour.value === undefined ? {} : { fiveHourPercent: fiveHour.value }),
    },
  };
}

/** A Users row's line under its name: email, signed in or out, locked, and its running CLIs (WPF's UsersWindow.Row). */
export function userFacts(user: UserRow): string {
  const count = user.runningClis.length;
  return [
    user.email,
    user.signedIn ? "signed in" : "signed out",
    ...(user.locked ? ["locked"] : []),
    ...(count > 0 ? [`${String(count)} running CLI${count === 1 ? "" : "s"}`] : []),
  ].join(" · ");
}

/** "3 logins." over the Users rows. */
export function loginCount(users: readonly UserRow[]): string {
  return `${String(users.length)} login${users.length === 1 ? "" : "s"}.`;
}

/** A credential row's state, never the password: "Saved" or "None saved", then what the last Save or Delete said. */
export function credentialState(row: Pick<UserCredentialRow, "hasCredential" | "message">): string {
  return [row.hasCredential ? "Saved" : "None saved", ...(row.message ? [row.message] : [])].join(" · ");
}

/** Why Lock, Delete and a credential's Save or Delete don't run here yet: they have no command (M.ORCH-T4037). */
export const NO_COMMAND_TIP =
  "Runs in the WPF dashboard for now: it has no command Electron can send yet (M.ORCH-T4037)";
