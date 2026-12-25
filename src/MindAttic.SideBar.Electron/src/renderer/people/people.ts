import type { ParamsOf, StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

export type UsersSlice = StateOf<typeof contract, "users">;
export type UserRow = UsersSlice["users"][number];
export type UserSignIn = NonNullable<UsersSlice["signIn"]>;
export type UserCredentialRow = UsersSlice["credentials"][number];
export type OrgLimitParams = ParamsOf<typeof contract, "cmd.orgs.limit">;

/** The default cutoffs User Settings' Defaults fills in (UsageCutoffs: 98% of the 5-hour window, 90% of the week). */
export const DEFAULT_FIVE_HOUR_PERCENT = 98;
export const DEFAULT_WEEKLY_PERCENT = 90;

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

/** A Users row's line under its name: email, signed in or out, its plan, locked, and its running CLIs (WPF's UsersWindow.Row). */
export function userFacts(user: UserRow): string {
  const count = user.runningClis.length;
  return [
    user.email,
    user.signedIn ? "signed in" : "signed out",
    ...(user.signedIn && user.plan ? [user.plan] : []),
    ...(user.locked ? ["locked"] : []),
    ...(count > 0 ? [`${String(count)} running CLI${count === 1 ? "" : "s"}`] : []),
  ].join(" · ");
}

/** A login's CLIs from the tabs slice and how many of them have their own window open (M.ORCH-T4986). */
export interface LoginWindows {
  readonly clis: number;
  readonly windows: number;
}

/** `email`'s CLIs in the tabs slice (matched ignoring case) and how many show their own window (windowShown, M.ORCH-T4983). */
export function loginWindowsOf(
  tabs: { readonly logins: readonly { readonly login: string; readonly tabs: readonly { readonly windowShown?: boolean }[] }[] } | undefined,
  email: string,
): LoginWindows {
  const own = tabs?.logins.find((entry) => entry.login.toLowerCase() === email.toLowerCase())?.tabs ?? [];
  return { clis: own.length, windows: own.filter((tab) => tab.windowShown === true).length };
}

/** "2 CLIs · 1 window open", "1 CLI · no window open", or "No CLIs". */
export function windowsFact({ clis, windows }: LoginWindows): string {
  if (clis === 0) return "No CLIs";
  const open = windows === 0 ? "no window open" : `${String(windows)} window${windows === 1 ? "" : "s"} open`;
  return `${String(clis)} CLI${clis === 1 ? "" : "s"} · ${open}`;
}

/** Why Start CLIs is off for a login, or undefined when it can start them: signed out, or locked. */
export function startClisProblem(user: { readonly signedIn: boolean; readonly locked: boolean }): string | undefined {
  return !user.signedIn ? "Signed out: sign this login in first" : user.locked ? "Locked: it can't open a CLI until it's unlocked" : undefined;
}

/** "3 logins." over the Users rows. */
export function loginCount(users: readonly UserRow[]): string {
  return `${String(users.length)} login${users.length === 1 ? "" : "s"}.`;
}

/** A credential row's state, never the password: "Saved" or "None saved", then what the last Save or Delete said. */
export function credentialState(row: Pick<UserCredentialRow, "hasCredential" | "message">): string {
  return [row.hasCredential ? "Saved" : "None saved", ...(row.message ? [row.message] : [])].join(" · ");
}

/** Delete's tooltip: why it's off while the login runs CLIs (Core refuses it then too), else what it does. */
export function deleteLoginTip(user: Pick<UserRow, "runningClis">): string {
  const running = user.runningClis.length;
  return running > 0
    ? `Close its ${running === 1 ? "running CLI" : `${String(running)} running CLIs`} first`
    : "Removes this login for good; its folder moves to a backup";
}

/** A login's Show CLI windows choice in User Settings (M.ORCH-T4926): follow the global setting, or its own. */
export type CliWindowsChoice = "global" | "show" | "hide";

/** `email`'s choice from the preferences slice's per-login list (matched ignoring case); "global" when it has none. */
export function cliWindowsChoice(list: readonly { readonly login: string; readonly show: boolean }[] | undefined, email: string): CliWindowsChoice {
  const own = list?.find((entry) => entry.login.toLowerCase() === email.toLowerCase());
  return own === undefined ? "global" : own.show ? "show" : "hide";
}

/** cmd.login.setCliWindows' show for `choice`: null follows the global setting. */
export const cliWindowsShow = (choice: CliWindowsChoice): boolean | null => (choice === "global" ? null : choice === "show");
