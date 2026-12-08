import { routePath } from "../../shared/deeplink";
import { openText, type AssignedSlice, type ReposSlice } from "../work/work";
import { auditFindings, type AuditSlice } from "./audit";

/** The panel route the Dashboard window shows (code/panel/dashboard); its window key, so a second open focuses it. */
export const DASHBOARD_PANEL = "dashboard";
export const dashboardRoute = (): string => routePath({ kind: "panel", name: DASHBOARD_PANEL });

/** One tab of the window: its key and label (with a count when it has one). */
export interface DashboardTab {
  readonly key: "repos" | "assigned" | "agents" | "audit";
  readonly label: string;
}

const counted = (label: string, count: number | undefined): string =>
  count ? `${label} (${count.toLocaleString()})` : label;

/**
 * The window's tabs over the slices: Repos (tiles and queue, its queue length), Assigned work, Agents, and Audit (the
 * last run's findings).
 */
export function dashboardTabs(
  repos: ReposSlice | undefined,
  assigned: AssignedSlice | undefined,
  audit?: AuditSlice,
): DashboardTab[] {
  const assignedCount = assigned?.logins.reduce((sum, login) => sum + login.assigned.length, 0);
  return [
    { key: "repos", label: counted("Repos", repos?.queue.length) },
    { key: "assigned", label: counted("Assigned work", assignedCount) },
    { key: "agents", label: "Agents" },
    { key: "audit", label: counted("Audit", auditFindings(audit)) },
  ];
}

/** The window's headline: how many repos are working and how many tickets stand open across them. */
export function dashboardHeadline(repos: ReposSlice | undefined): string {
  if (!repos) return "Connecting to the backend...";
  const working = repos.repos.filter((repo) => repo.state === "working").length;
  const open = repos.repos.reduce((sum, repo) => sum + repo.openTickets, 0);
  return [
    `${repos.repos.length.toLocaleString()} repos`,
    working > 0 ? `${working.toLocaleString()} working` : "",
    openText(open),
  ]
    .filter(Boolean)
    .join(" · ");
}

/**
 * The Dashboard window command: `route` in a window of its own through `openWindow` where the shell has them, else (or
 * when that fails) in this window through `open`.
 */
export async function openDashboardWindow(
  open: (route: string) => void,
  openWindow?: (route: string) => Promise<void>,
): Promise<void> {
  const route = dashboardRoute();
  if (!openWindow) {
    open(route);
    return;
  }
  try {
    await openWindow(route);
  } catch {
    open(route);
  }
}
