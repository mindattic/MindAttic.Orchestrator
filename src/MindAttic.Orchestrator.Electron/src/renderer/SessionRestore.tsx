import { currentLocation, formatLocation, navigateTo } from "@mindattic/electron-shell";
import { useEffect, useRef } from "react";
import { host } from "./host";
import {
  cliFallback,
  isStartPage,
  parseSession,
  SESSION_KEY,
  sessionOf,
  shownPath,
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
 * whose CLI is gone to its login's page. A window still on its start page once the sessions and tabs slices are in opens
 * on the tab the host kept as on screen (M.ORCH-T4349); a page it was asked for stands. The
 * tabs of a run that didn't close are reopened by UiHost itself at start (M.ORCH-T4085), so nothing here offers them.
 */
export function SessionRestore() {
  const tabs = host.useHostState("tabs");
  const tabsRef = useRef(tabs);
  const pending = useRef(start.restored);
  const sessions = host.useHostState("sessions");
  const opened = useRef(false);

  useEffect(() => {
    if (!start.main) return;
    const save = () => {
      const session = sessionOf(formatLocation(currentLocation()), tabsRef.current);
      if (session) write(SESSION_KEY, JSON.stringify(session));
    };
    globalThis.addEventListener("hashchange", save);
    return () => {
      globalThis.removeEventListener("hashchange", save);
    };
  }, []);

  useEffect(() => {
    tabsRef.current = tabs;
    if (!start.main || !tabs) return;
    const restored = pending.current;
    if (restored) {
      pending.current = undefined;
      const to = cliFallback(restored, tabs);
      if (to && formatLocation(currentLocation()) === restored.path) {
        navigateTo(to, { replace: true });
        return;
      }
    }
    const session = sessionOf(formatLocation(currentLocation()), tabs);
    if (session) write(SESSION_KEY, JSON.stringify(session));
  }, [tabs]);

  useEffect(() => {
    if (!start.main || opened.current || !sessions || !tabs) return;
    opened.current = true;
    const to = isStartPage(formatLocation(currentLocation())) ? shownPath(sessions.shown, tabs) : undefined;
    if (to) navigateTo(to, { replace: true });
  }, [sessions, tabs]);

  return null;
}
