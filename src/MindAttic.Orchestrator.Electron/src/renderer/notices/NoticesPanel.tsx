import { Button, Modal, StatusBarItem } from "@mindattic/electron-react";
import { useState } from "react";
import { host } from "../host";
import { canDismiss, noticesText, noticeTone } from "./toastBridge";
import "./notices.css";
import { TicketText } from "../shared/TicketLink";

const WARNING = "\uE7BA";

export interface NoticesPanelProps {
  readonly open: boolean;
  readonly onClose: () => void;
}

/** WPF's NoticesWindow: every red and orange message in full, each Core lets dismiss with its Dismiss. */
export function NoticesPanel({ open, onClose }: NoticesPanelProps) {
  const notices = host.useHostState("notices")?.notices ?? [];
  const dismiss = host.useHostCall("cmd.notices.dismiss");
  const footer = (
    <>
      <Button
        disabled={notices.length === 0}
        title="Copies every message and its detail to the clipboard"
        onClick={() => void navigator.clipboard.writeText(noticesText(notices))}
      >
        Copy all
      </Button>
      <Button variant="primary" onClick={onClose}>
        Close
      </Button>
    </>
  );
  return (
    <Modal open={open} onClose={onClose} title="Notifications" size="lg" footer={footer}>
      <div className="orch-notices" data-testid="notices">
        {notices.length === 0 ? <p className="orch-notices__none">No problems or warnings.</p> : null}
        {notices.map((notice) => (
          <div key={`${notice.id}|${notice.text}`} className="orch-notice">
            <span className={`orch-notice__text orch-notice__text--${noticeTone(notice)}`}>
              <TicketText text={notice.text} />
            </span>
            {notice.detail ? (
              <span className="orch-notice__detail">
                <TicketText text={notice.detail} />
              </span>
            ) : null}
            {canDismiss(notice) ? (
              <Button
                title="Hides this message on every machine in the mesh until it changes"
                onClick={() => void dismiss.call({ id: notice.id, text: notice.text })}
              >
                Dismiss
              </Button>
            ) : null}
          </div>
        ))}
      </div>
    </Modal>
  );
}

/** The status bar's notices button: the red and orange messages counted in the worst one's colour; it opens the notices view. */
export function NoticesStatus() {
  const slice = host.useHostState("notices");
  const [open, setOpen] = useState(false);
  const tone = slice?.level === "error" ? "bad" : slice?.level === "warning" ? "warn" : "muted";
  const tip = slice && slice.toolTip.length > 0 ? slice.toolTip : "No problems or warnings";
  return (
    <>
      <StatusBarItem
        icon={WARNING}
        tone={tone}
        title={tip}
        aria-label={tip}
        onClick={() => {
          setOpen(true);
        }}
        data-testid="notices-status"
      >
        {slice?.countText}
      </StatusBarItem>
      <NoticesPanel
        open={open}
        onClose={() => {
          setOpen(false);
        }}
      />
    </>
  );
}
