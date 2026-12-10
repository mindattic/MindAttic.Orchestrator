import { currentLocation, formatLocation, navigateTo } from "@mindattic/electron-shell";
import { useCallback, useEffect, useRef } from "react";
import { host } from "./host";
import {
  cliFallback,
  pageStart,
  parseSession,
  SESSION_KEY,
  sessionOf,
  sharedPage,
  startPath,
  type SavedSession,
} from "./restore";

interface Start {
  /** This is the main window (it started on no route of its own); only it saves the session. */
  readonly main: boolean;
  /** The saved page it went to, checked again once the tabs slice is in. */
  readonly restored?: SavedSession;
}

let start: Start = { main: false };

function read(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function write(key: string, value: string | undefined) {
  try {
    if (value === undefined) localStorage.removeItem(key);
    else localStorage.setItem(key, value);
  } catch {
    // Storage blocked: the next start opens on the default page.
  }
}

/** At start, before the app mounts: the main window goes back to the page it last showed on this machine. */
export function beginSessionRestore() {
  const hash = globalThis.location.hash;
  const main = hash.replace(/^#/, "").replace(/^\/+/, "") === "";
  if (!main) return;
  const saved = parseSession(read(SESSION_KEY));
  const path = startPath(saved, hash);
  if (path) navigateTo(path, { replace: true });
  start = { main, ...(path && saved ? { restored: saved } : {}) };
}

/**
 * Keeps the main window's page saved on this machine as it changes, and once the tabs slice is in moves a restored CLI page
 * whose CLI is gone to its login's page. A window still on its start page, or on the page its own storage gave back, opens
 * on the tab the host kept as on screen as soon as the sessions and tabs slices hold it open, waiting through slices that
 * don't yet (a window that connects while UiHost is still reopening the last run's tabs); a page it was asked for, or moved
 * to, stands (M.ORCH-T4349). The page UiHost keeps as this machine's wins over both once its CLI, if it is one, is open, and
 * after that start decision each page the window moves to is reported back with cmd.sessions.page, so all four frontends open
 * on one page; with no kept page (an older UiHost, or none reported yet) the window's own storage and the shown tab decide
 * (M.ORCH-T4669) without waiting: it goes to the shown tab if that is open and otherwise stands, and reports the page at once
 * (M.ORCH-T4671). The host's tab wins over the window's own saved page because each frontend keeps its own storage, so four of them
 * on one UiHost would otherwise open on four different pages (M.ORCH-T4657). The
 * tabs of a run that didn't close are reopened by UiHost itself at start (M.ORCH-T4085), so nothing here offers them.
 */
export function SessionRestore() {
  const tabs = host.useHostState("tabs");
  const tabsRef = useRef(tabs);
  const pending = useRef(start.restored);
  const sessions = host.useHostState("sessions");
  const opened = useRef(false);
  const savedPath = useRef(start.restored?.path);
  const keepPage = host.useHostCall("cmd.sessions.page");
  const keepPageRef = useRef(keepPage);
  const reported = useRef<string | undefined>(undefined);

  useEffect(() => {
    keepPageRef.current = keepPage;
  });

  const report = useCallback((session: SavedSession) => {
    const key = JSON.stringify(session);
    if (!opened.current || reported.current === key) return;
    reported.current = key;
    keepPageRef.current.call(session).catch(() => undefined);
  }, []);

  useEffect(() => {
    if (!start.main) return;
    const save = () => {
      const session = sessionOf(formatLocation(currentLocation()), tabsRef.current);
      if (!session) return;
      write(SESSION_KEY, JSON.stringify(session));
      report(session);
    };
    globalThis.addEventListener("hashchange", save);
    return () => {
      globalThis.removeEventListener("hashchange", save);
    };
  }, [report]);

  useEffect(() => {
    tabsRef.current = tabs;
    if (!start.main || !tabs) return;
    const restored = pending.current;
    if (restored) {
      pending.current = undefined;
      const to = cliFallback(restored, tabs);
      if (to && formatLocation(currentLocation()) === restored.path) {
        savedPath.current = to;
        navigateTo(to, { replace: true });
        return;
      }
    }
    const session = sessionOf(formatLocation(currentLocation()), tabs);
    if (!session) return;
    write(SESSION_KEY, JSON.stringify(session));
    report(session);
  }, [tabs, report]);

  useEffect(() => {
    if (!start.main || opened.current || !sessions || !tabs) return;
    const page: SavedSession | undefined = sharedPage(sessions.page);
    const { done, to } = pageStart(formatLocation(currentLocation()), savedPath.current, page, sessions.shown, tabs);
    opened.current = done;
    if (to) navigateTo(to, { replace: true });
    if (!done) return;
    reported.current = page && !to ? JSON.stringify(page) : undefined;
    const session = sessionOf(formatLocation(currentLocation()), tabs);
    if (session) report(session);
  }, [sessions, tabs, report]);

  return null;
}
