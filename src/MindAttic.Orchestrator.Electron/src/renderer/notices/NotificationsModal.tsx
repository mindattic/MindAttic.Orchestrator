import { Button, ListView, Modal, StatusBarItem } from "@mindattic/electron-react";
import { navigateTo } from "@mindattic/electron-shell";
import { openRoute } from "../app/routes";
import { host } from "../host";
import { badgeLabel, toastItemRoute, toastLight, type ToastItem } from "./inbox";
import "./notices.css";

type Read = (item: ToastItem) => void;

/** One notification as WPF's row: its accent light and title (which opens its CLI or ticket), its text, and the dismiss X. */
export function NotificationCard({ item, onOpen, onDismiss }: { readonly item: ToastItem; readonly onOpen: Read; readonly onDismiss: Read }) {
  return (
    <div className="orch-toast" aria-label={item.row.title} data-testid="notification-row">
      <div className="orch-toast__body">
        <button type="button" className="orch-toast__title" aria-label={`Open: ${item.row.title}`} onClick={() => { onOpen(item); }}>
          <span className={`orch-toast__light orch-toast__light--${toastLight(item.row.kind)}`} aria-hidden />
          {item.row.title}
        </button>
        <div className="orch-toast__text">{item.row.text}</div>
      </div>
      <Button title="Dismiss" aria-label={`Dismiss ${item.row.title}`} onClick={() => { onDismiss(item); }}>
        {"✕"}
      </Button>
    </div>
  );
}

/** panel/notifications: WPF's Notifications modal, the shared toasts newest first; opening or dismissing one deletes it everywhere. */
export function NotificationsModal() {
  const slice = host.useHostState("notifications");
  const markRead = host.useHostCall("cmd.notifications.markRead");
  const toasts = slice?.toasts ?? [];
  const read: Read = (item) => void markRead.call({ ids: [item.id] });
  const onClose = () => {
    navigateTo("/");
  };
  const onOpen: Read = (item) => {
    read(item);
    const route = toastItemRoute(item.row);
    if (route) openRoute(route);
    else onClose();
  };
  return (
    <Modal
      open
      onClose={onClose}
      title={slice?.title ?? "Notifications"}
      footer={
        <Button variant="primary" onClick={onClose}>
          Close
        </Button>
      }
    >
      <ListView
        className="orch-toasts"
        data-testid="notifications"
        label="Notifications"
        items={toasts}
        getKey={(item) => item.id}
        getLabel={(item) => item.row.title}
        renderItem={(item) => <NotificationCard item={item} onOpen={onOpen} onDismiss={read} />}
        rowHeight={64}
        measureRows
        selectionMode="none"
        emptyText="No notifications."
      />
    </Modal>
  );
}

/** The Inbox and Notifications badges, WPF's "Inbox (3)" and "Notifications (2)", each opening its modal. */
export function NoticeBadgesStatus() {
  const inbox = host.useHostState("inbox");
  const notifications = host.useHostState("notifications");
  return (
    <>
      <StatusBarItem
        tone={inbox?.badge ? "warn" : "muted"}
        title={inbox?.badge ? inbox.toolTip : "Nothing is waiting on you"}
        onClick={() => { openRoute({ kind: "panel", name: "inbox" }); }}
        data-testid="inbox-badge"
      >
        {badgeLabel("Inbox", inbox?.badge)}
      </StatusBarItem>
      <StatusBarItem
        tone={notifications?.badge ? "default" : "muted"}
        title={notifications?.badge ? notifications.title : "No notifications"}
        onClick={() => { openRoute({ kind: "panel", name: "notifications" }); }}
        data-testid="notifications-badge"
      >
        {badgeLabel("Notifications", notifications?.badge)}
      </StatusBarItem>
    </>
  );
}
