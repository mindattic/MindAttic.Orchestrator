import type { MindatticApi } from "@mindattic/electron-bridge";
import { toast, usePlatform, type ToastAction } from "@mindattic/electron-react";
import {
  markNotificationRead,
  NotificationBell,
  notificationSnapshot,
  notify,
  recordNotification,
  subscribeNotifications,
} from "@mindattic/electron-react/rich";
import { useEffect, useRef } from "react";
import { deepLinkUrl } from "../../shared/deeplink";
import { openRoute } from "../app/routes";
import { host } from "../host";
import {
  newlyWaiting,
  sharedToastChanges,
  toastDuration,
  toastKindOf,
  toastRoute,
  waitingNotice,
} from "./toastBridge";

/** This host's map of shared toast id to the history entry recorded for it, kept beside the kit's saved history. */
const SHARED_KEY = "orchestrator.sharedToasts";

function loadShared(): Map<string, string> {
  try {
    const saved: unknown = JSON.parse(localStorage.getItem(SHARED_KEY) ?? "[]");
    return new Map(Array.isArray(saved) ? (saved as [string, string][]) : []);
  } catch {
    return new Map();
  }
}

function saveShared(known: ReadonlyMap<string, string>): void {
  try {
    localStorage.setItem(SHARED_KEY, JSON.stringify([...known]));
  } catch {
    // Storage full or off: the bell still works for this run.
  }
}

/**
 * The bell's history follows UiHost's shared notifications slice (M.ORCH-T4605), so Electron, Tauri, the WPF shell and the
 * MAUI app show the same unread toasts however long each has been open: every alive shared toast is recorded once (by its
 * id, so the toast() of the same event updates that entry), and one opened or dismissed in any frontend is marked read here.
 * Every other unread entry is marked read too, whenever the slice or the history changes (M.ORCH-T4656): one saved from an
 * earlier run, a toast whose shared row went while this window was closed, an in-app stand-in for a desktop notification.
 * Otherwise each window's bell counts what it alone has seen, and four frontends on one UiHost show four different counts.
 */
function useSharedToastHistory(): void {
  const slice = host.useHostState("notifications");
  const known = useRef<Map<string, string> | undefined>(undefined);
  useEffect(() => {
    if (!slice) return;
    known.current ??= loadShared();
    const map = known.current;
    const { add, read } = sharedToastChanges(
      map,
      slice.toasts.map((t) => t.id),
    );
    for (const item of slice.toasts) {
      if (!add.includes(item.id)) continue;
      const time = Date.parse(item.row.at);
      map.set(
        item.id,
        recordNotification({
          toastId: item.id,
          level: toastKindOf(item.row.kind),
          title: item.row.title,
          message: item.row.text,
          source: "Orchestrator",
          ...(Number.isNaN(time) ? {} : { time }),
        }),
      );
    }
    for (const id of read) {
      const entry = map.get(id);
      if (entry) markNotificationRead(entry);
      map.delete(id);
    }
    if (add.length > 0 || read.length > 0) saveShared(map);
    settleUnread(map);
  }, [slice]);
  // Entries restored from the last run arrive after the first slice, so settle again whenever the history changes.
  useEffect(
    () =>
      subscribeNotifications(() => {
        if (known.current) settleUnread(known.current);
      }),
    [],
  );
}

/** Marks read every unread history entry that isn't one of the shared toasts still alive (`alive`: toast id to entry id). */
function settleUnread(alive: ReadonlyMap<string, string>): void {
  const keep = new Set(alive.values());
  for (const entry of notificationSnapshot().entries) {
    if (!entry.read && !keep.has(entry.id)) markNotificationRead(entry.id);
  }
}

/** Every `event.toast` as a kit toast (and so in the notification history); Open and Dismiss delete its shared row. */
function useToastBridge(): void {
  const markRead = host.useHostCall("cmd.notifications.markRead");
  host.useHostEvent("toast", (event) => {
    const read = () => void markRead.call({ ids: [event.id] });
    const route = toastRoute(event);
    const actions: ToastAction[] = [
      ...(route
        ? [
            {
              label: "Open",
              onClick: () => {
                openRoute(route);
                read();
              },
            },
          ]
        : []),
      { label: "Dismiss", onClick: read },
    ];
    const duration = toastDuration(event.lifetime);
    toast({
      id: event.id,
      title: event.title,
      message: event.text,
      kind: toastKindOf(event.kind),
      actions,
      ...(duration ? { duration } : {}),
    });
  });
}

/**
 * A desktop notification each time a CLI starts waiting on the person (the waiting slice is Core's, so which CLIs wait
 * and when a wait starts over are Core's rules); clicking it opens that CLI through its orchestrator:// link (Electron's
 * preload), or else through the shell's ShellApi.notify with its onClick (the Tauri kit's, M.ORCH-T4570). Held back
 * while the notification center's Do Not Disturb is on; an in-app notification stands in where the OS shows none.
 */
function useWaitingNotifications(): void {
  const shell = usePlatform();
  const waiting = host.useHostState("waiting");
  const tabs = host.useHostState("tabs");
  const seen = useRef<ReadonlySet<string> | undefined>(undefined);
  const latestTabs = useRef(tabs);
  useEffect(() => {
    latestTabs.current = tabs;
  }, [tabs]);
  useEffect(() => {
    if (!waiting) return;
    const fresh = newlyWaiting(seen.current, waiting.keys);
    seen.current = new Set(waiting.keys);
    if (fresh.length === 0 || notificationSnapshot().doNotDisturb) return;
    const desktop = (globalThis as { readonly mindattic?: MindatticApi }).mindattic?.desktop;
    for (const key of fresh) {
      const notice = waitingNotice(key, latestTabs.current);
      const inApp = () =>
        notify({
          title: notice.title,
          message: notice.body,
          level: "warning",
          source: "Waiting",
          actions: [
            {
              label: "Open",
              onClick: () => {
                openRoute(notice.route);
              },
            },
          ],
        });
      const shown = desktop
        ? desktop.notify({ title: notice.title, body: notice.body, link: deepLinkUrl(notice.route) })
        : shell.notify?.({
            title: notice.title,
            body: notice.body,
            onClick: () => {
              openRoute(notice.route);
            },
          });
      if (!shown) {
        inApp();
        continue;
      }
      void shown.then((ok) => ok || inApp(), inApp);
    }
  }, [waiting, shell]);
}

/** The status bar's notification bell (the kit's history of every toast) and the bridges that fill it. */
export function NotificationsStatus() {
  useToastBridge();
  useSharedToastHistory();
  useWaitingNotifications();
  return <NotificationBell data-testid="notification-bell" />;
}
