import { toast } from "@mindattic/electron-react";
import { currentLocation, formatLocation, navigateTo } from "@mindattic/electron-shell";
import { useEffect, useRef } from "react";
import { host } from "./host";
import {
  cliFallback,
  parseSession,
  SESSION_KEY,
  SESSION_RESTORE_TIP,
  sessionOf,
  startPath,
  type SavedSession,
} from "./restore";

/** Set while a run is open, cleared when it closes: still set at start means the last run didn't close. */
const OPEN_KEY = "orch.session.open";

interface Start {
  /** This is the main window (it started on no route of its own); only it saves the session. */
  readonly main: boolean;
  /** The saved page it went to, checked again once the tabs slice is in. */
  readonly restored?: SavedSession;
  /** The last run didn't close. */
  readonly unclean: boolean;
}

let start: Start = { main: false, unclean: false };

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
  start = { main, unclean: read(OPEN_KEY) === "true", ...(path && saved ? { restored: saved } : {}) };
  write(OPEN_KEY, "true");
  globalThis.addEventListener("beforeunload", () => {
    write(OPEN_KEY, undefined);
  });
}

/**
 * Keeps the main window's page saved on this machine as it changes, and once the tabs slice is in moves a restored CLI page
 * whose CLI is gone to its login's page. After a run that didn't close, says why its tabs aren't offered back yet.
 */
export function SessionRestore() {
  const tabs = host.useHostState("tabs");
  const tabsRef = useRef(tabs);
  const pending = useRef(start.restored);

  useEffect(() => {
    if (!start.main) return;
    if (start.unclean) toast({ kind: "info", message: SESSION_RESTORE_TIP });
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

  return null;
}
