import { parseRoute, routePath } from "../shared/deeplink";
import type { TabsSlice } from "./tabs/tabStrip";

/**
 * Where this machine's window was at its last close, kept in this machine's own storage and never synced (the selected CLI
 * is per machine, as WPF keeps each node's): the page on screen and, when it was a CLI, that CLI's login. The window's bounds
 * and maximised state are the kit's (electron-main's WindowStateStore); which panels were open is the kit's PanelsProvider.
 */
export interface SavedSession {
  /** The route on screen, e.g. "/code/cli/abc" or "/tickets/M.ORCH-T1". */
  readonly path: string;
  /** The login of the CLI on screen, so a CLI gone since lands on its login's page. */
  readonly login?: string;
}

/** The storage key of this machine's saved session. */
export const SESSION_KEY = "orch.session";

/** The Code area's own pages, Home and Variants, which name no route but are pages a window can be on and share. */
const CODE_PAGES: ReadonlySet<string> = new Set(["code", "code/variants"]);

/** Whether `path` is a page to save and share: a route, or Home or Variants (M.ORCH-T4709). */
export function isPage(path: string): boolean {
  return parseRoute(path) !== undefined || CODE_PAGES.has(pageKey(path));
}

/** The saved session read back, or undefined when there is none or it isn't one. */
export function parseSession(text: string | null): SavedSession | undefined {
  if (!text) return undefined;
  try {
    const raw = JSON.parse(text) as unknown;
    if (typeof raw !== "object" || raw === null) return undefined;
    const { path, login } = raw as Record<string, unknown>;
    if (typeof path !== "string" || !isPage(path)) return undefined;
    return typeof login === "string" && login ? { path, login } : { path };
  } catch {
    return undefined;
  }
}

/** The session to save for page `path`: its login too when it is a CLI's page; undefined for a path that isn't a page. */
export function sessionOf(path: string, tabs: TabsSlice | undefined): SavedSession | undefined {
  const route = parseRoute(path);
  if (!route) return isPage(path) ? { path } : undefined;
  if (route.kind !== "cli") return { path };
  const login = tabs?.logins.find((entry) => entry.tabs.some((tab) => tab.id === route.tabId))?.login;
  return login ? { path, login } : { path };
}

/**
 * The first restore step, at start: the saved page, but only in a window that started on no route of its own. A window
 * opened on a route (a secondary window, or a start link already in its address) keeps it, and an orchestrator:// link the
 * app was started with is routed after this, so it wins.
 */
export function startPath(saved: SavedSession | undefined, startHash: string): string | undefined {
  const hash = startHash.replace(/^#/, "").replace(/^\/+/, "");
  if (hash !== "") return undefined;
  return saved?.path;
}

/**
 * The second step, once the tabs slice is in: a restored CLI page whose CLI is gone moves to its login's page, else to the
 * Code area; undefined when the page stands (any other page, or a CLI still open).
 */
export function cliFallback(saved: SavedSession, tabs: TabsSlice): string | undefined {
  const route = parseRoute(saved.path);
  if (route?.kind !== "cli") return undefined;
  if (tabs.logins.some((entry) => entry.tabs.some((tab) => tab.id === route.tabId))) return undefined;
  const login = saved.login && tabs.logins.find((entry) => entry.login.toLowerCase() === saved.login?.toLowerCase());
  return login ? routePath({ kind: "login", email: login.login }) : "/code";
}

/** `path` without its "#", query, outer slashes and case, so "#/flow/", "/flow" and "flow" are one page. */
function pageKey(path: string): string {
  return path
    .replace(/^#/, "")
    .replace(/[?#].*$/s, "")
    .replace(/^\/+|\/+$/g, "")
    .toLowerCase();
}

/** Whether `path` is the page a window starts on when nothing asked for another: no route yet, or the Code area's home. */
export function isStartPage(path: string): boolean {
  const rest = pageKey(path);
  return rest === "" || rest === "code";
}

/**
 * Where the main window goes for the tab the host kept as on screen (M.ORCH-T4349, M.ORCH-T4657), given the page `here` it
 * is on and the page `restored` its own storage gave it. While it is still on its start page or that restored page it waits
 * for the shown tab to be open (UiHost reopens the last run's tabs at start, so the first slices can hold none of them) and
 * then goes there; once it is on any other page (a start link, or the person moved) it stays and stops waiting.
 */
export function shownStart(
  here: string,
  restored: string | undefined,
  shown: string | null | undefined,
  tabs: TabsSlice,
): { readonly done: boolean; readonly to?: string } {
  if (!isStartPage(here) && (restored === undefined || pageKey(here) !== pageKey(restored))) return { done: true };
  const to = shownPath(shown, tabs);
  return to ? { done: true, to } : { done: false };
}

/**
 * The page UiHost keeps as this machine's (the sessions slice's `page`, M.ORCH-T4668) read back, or undefined when there is
 * none (an older UiHost, or none reported yet) or its path isn't a page.
 */
export function sharedPage(
  page: { readonly path?: unknown; readonly login?: unknown } | undefined,
): SavedSession | undefined {
  if (typeof page?.path !== "string" || !isPage(page.path)) return undefined;
  return typeof page.login === "string" && page.login ? { path: page.path, login: page.login } : { path: page.path };
}

/**
 * Where the main window goes at start for this machine's shared page (M.ORCH-T4669), so every frontend on one UiHost opens on
 * the same page. Like shownStart it acts only while the window is still on its start page or the page its own storage gave
 * it; a CLI page waits until its tab is open, going meanwhile to the shown tab once that one is. With no shared page it never
 * waits (M.ORCH-T4671): it goes to the shown tab when that one is open and otherwise stands where it is, so the page is
 * decided, and reported, as soon as the sessions and tabs slices are in.
 */
export function pageStart(
  here: string,
  restored: string | undefined,
  page: SavedSession | undefined,
  shown: string | null | undefined,
  tabs: TabsSlice,
): { readonly done: boolean; readonly to?: string } {
  if (!page) return { ...shownStart(here, restored, shown, tabs), done: true };
  if (!isStartPage(here) && (restored === undefined || pageKey(here) !== pageKey(restored))) return { done: true };
  const route = parseRoute(page.path);
  if (route?.kind === "cli" && !tabs.logins.some((entry) => entry.tabs.some((tab) => tab.id === route.tabId))) {
    return shownStart(here, restored, shown, tabs);
  }
  return pageKey(here) === pageKey(page.path) ? { done: true } : { done: true, to: page.path };
}

/** The page of the tab the host kept as on screen (the sessions slice's `shown`, M.ORCH-T4349); undefined once it is closed. */
export function shownPath(shown: string | null | undefined, tabs: TabsSlice): string | undefined {
  if (!shown || !tabs.logins.some((entry) => entry.tabs.some((tab) => tab.id === shown))) return undefined;
  return routePath({ kind: "cli", tabId: shown });
}

/** The page of login `email`'s chosen tab (the sessions slice's `chosen`); undefined when it has none, or it is closed. */
export function chosenPath(
  chosen: Readonly<Record<string, string>> | undefined,
  email: string,
  tabs: TabsSlice,
): string | undefined {
  const login = tabs.logins.find((entry) => entry.login.toLowerCase() === email.toLowerCase());
  const tabId = login && chosen?.[login.login];
  return tabId && login.tabs.some((tab) => tab.id === tabId) ? routePath({ kind: "cli", tabId }) : undefined;
}
