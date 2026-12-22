import { parseRoute } from "../../shared/deeplink";
import type { TabsSlice } from "../notices/toastBridge";

/** The longest between two reports of what the window shows, whatever the poll interval: a report also renews the row before it expires. */
export const PRESENCE_REPORT_MS = 20_000;

/** This window's own id for its life (M.ORCH-T4851): each of a machine's windows selects on its own, and UiHost names every
 * CLI any of them shows. */
export const PRESENCE_WINDOW = crypto.randomUUID();

/** What cmd.presence.report carries: the CLI tab on screen, every CLI tab open (a chat's tab by its chatId, as a terminal's), and the person's last input. */
export interface PresenceReport {
  readonly shown?: string;
  readonly open: string[];
  readonly lastInputAt: string;
  readonly window: string;
}

/** The report for a window at route `hash` with `tabs` open, last used at `lastInputMs`: the tab shown only while its terminal is. */
export function presenceReport(hash: string, tabs: TabsSlice | undefined, lastInputMs: number): PresenceReport {
  const open = (tabs?.logins ?? []).flatMap((login) => login.tabs.map((tab) => tab.id));
  const route = parseRoute(hash);
  const shown = route?.kind === "cli" && open.includes(route.tabId) ? route.tabId : undefined;
  return { ...(shown ? { shown } : {}), open, lastInputAt: new Date(lastInputMs).toISOString(), window: PRESENCE_WINDOW };
}
