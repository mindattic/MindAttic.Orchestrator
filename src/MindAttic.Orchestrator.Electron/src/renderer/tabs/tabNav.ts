import type { OrchestratorRoute } from "../../shared/deeplink";
import { loginOfTab, loginTabs, type LoginTabsEntry, type TabsSlice } from "./tabStrip";

/** The login on screen: the routed CLI's on cli/{tabId}, login {email} on login/{email}; undefined on any other page. */
export function shownLogin(slice: TabsSlice | undefined, route: OrchestratorRoute | undefined): LoginTabsEntry | undefined {
  if (route?.kind === "cli") return loginOfTab(slice, route.tabId);
  return route?.kind === "login" ? loginTabs(slice, route.email) : undefined;
}

/**
 * The index `by` (+1 or -1) from `at` among `count`, cycling, as WPF's Step: from none shown (-1) the first going forward
 * and the last going back. Undefined when there is nowhere else to go.
 */
export function stepIndex(count: number, at: number, by: 1 | -1): number | undefined {
  if (count === 0 || (count === 1 && at === 0)) return undefined;
  if (at < 0) return by > 0 ? 0 : count - 1;
  return (((at + by) % count) + count) % count;
}

/** Ctrl+Tab and Ctrl+Shift+Tab: the next or previous login's page, cycling through every login in the tabs slice. */
export function stepLoginRoute(
  slice: TabsSlice | undefined,
  route: OrchestratorRoute | undefined,
  by: 1 | -1,
): OrchestratorRoute | undefined {
  const logins = slice?.logins ?? [];
  const shown = shownLogin(slice, route);
  const index = stepIndex(logins.length, shown ? logins.indexOf(shown) : -1, by);
  const next = index === undefined ? undefined : logins[index];
  return next && { kind: "login", email: next.login };
}

/** Ctrl+Right and Ctrl+Left: the next or previous CLI of the shown login's, cycling. */
export function stepCliRoute(
  slice: TabsSlice | undefined,
  route: OrchestratorRoute | undefined,
  by: 1 | -1,
): OrchestratorRoute | undefined {
  const tabs = shownLogin(slice, route)?.tabs ?? [];
  const at = route?.kind === "cli" ? tabs.findIndex((tab) => tab.id === route.tabId) : -1;
  const index = stepIndex(tabs.length, at, by);
  const next = index === undefined ? undefined : tabs[index];
  return next && { kind: "cli", tabId: next.id };
}

/**
 * Ctrl+J, as Core's WaitingClis.NextIndex: of the waiting CLIs (`keys`, oldest wait first) the one after the shown CLI
 * when it is one of them, wrapping to the first; otherwise the first. Undefined when none waits.
 */
export function nextWaitingRoute(
  keys: readonly string[],
  route: OrchestratorRoute | undefined,
): OrchestratorRoute | undefined {
  if (keys.length === 0) return undefined;
  const at = route?.kind === "cli" ? keys.indexOf(route.tabId) : -1;
  const tabId = keys[at < 0 ? 0 : (at + 1) % keys.length];
  return tabId === undefined ? undefined : { kind: "cli", tabId };
}
