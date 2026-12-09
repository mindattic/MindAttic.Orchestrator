import type { MindatticApi } from "@mindattic/electron-bridge";
import { toast, usePlatform, type ToastAction } from "@mindattic/electron-react";
import { NotificationBell, notificationSnapshot, notify } from "@mindattic/electron-react/rich";
import { useEffect, useRef } from "react";
import { deepLinkUrl } from "../../shared/deeplink";
import { openRoute } from "../app/routes";
import { host } from "../host";
import { newlyWaiting, toastDuration, toastKindOf, toastRoute, waitingNotice } from "./toastBridge";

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
  useWaitingNotifications();
  return <NotificationBell data-testid="notification-bell" />;
}
