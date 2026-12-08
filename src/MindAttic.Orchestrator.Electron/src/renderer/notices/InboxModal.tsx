import { Button, ListView, Modal, Select } from "@mindattic/electron-react";
import { navigateTo } from "@mindattic/electron-shell";
import { useState } from "react";
import { host } from "../host";
import { TicketLink } from "../shared/TicketLink";
import { actResultText, canDelegate, inboxButtons, type InboxAction, type InboxRow } from "./inbox";
import "./notices.css";

type Act = (row: InboxRow, action: InboxAction, assignee?: string) => void;

/** WPF's Delegate picker and button: assigns the row to the chosen person, or Unassigned hands it out again. */
function DelegatePicker({ row, onAct }: { readonly row: InboxRow; readonly onAct: Act }) {
  const people = host.useHostState("assigned")?.people ?? [];
  const [assignee, setAssignee] = useState(row.assignee ?? "");
  return (
    <span className="orch-inbox__delegate">
      <Select
        aria-label={`Delegate ${row.id} to`}
        options={people.map((person) => ({ value: person.email ?? "", label: person.name }))}
        value={assignee}
        onValueChange={setAssignee}
      />
      <Button
        title="Assign it to the picker's choice (Unassigned hands it out again)"
        aria-label={`Delegate ${row.id}`}
        onClick={() => {
          onAct(row, "delegate", assignee || undefined);
        }}
      >
        Delegate
      </Button>
    </span>
  );
}

/** One inbox row as WPF's card: kind, id (a ticket link) and where; the title; its buttons; the command with Copy. */
export function InboxCard({ row, onAct }: { readonly row: InboxRow; readonly onAct: Act }) {
  const buttons = inboxButtons(row);
  return (
    <div className="orch-inbox__row" aria-label={row.accessibleName} data-testid="inbox-row">
      <div className="orch-inbox__head">
        <span className="orch-inbox__kind">{row.kind}</span>
        {row.isTicket && row.ticketId ? <TicketLink id={row.ticketId} /> : <strong>{row.id}</strong>}
        <span className="orch-inbox__where">{row.where}</span>
      </div>
      <div className="orch-inbox__title">{row.title}</div>
      {buttons.length > 0 || canDelegate(row) ? (
        <div className="orch-inbox__buttons">
          {buttons.map((button) => (
            <Button
              key={button.action}
              variant={button.primary ? "primary" : undefined}
              title={button.tip}
              aria-label={button.name}
              onClick={() => {
                onAct(row, button.action);
              }}
            >
              {button.label}
            </Button>
          ))}
          {canDelegate(row) ? <DelegatePicker row={row} onAct={onAct} /> : null}
        </div>
      ) : null}
      {row.action ? (
        <div className="orch-inbox__command">
          <code>{row.action}</code>
          <Button title="Copy the command" aria-label={`Copy the command: ${row.action}`} onClick={() => void navigator.clipboard.writeText(row.action)}>
            Copy
          </Button>
        </div>
      ) : null}
    </div>
  );
}

/** panel/inbox: WPF's Inbox modal, everything waiting on the owner, each row acted on through cmd.inbox.act. */
export function InboxModal() {
  const inbox = host.useHostState("inbox");
  const act = host.useHostCall("cmd.inbox.act");
  const start = host.useHostCall("cmd.queue.start");
  const release = host.useHostCall("cmd.queue.release");
  const [message, setMessage] = useState("");
  const rows = inbox?.rows ?? [];
  const onAct: Act = (row, action, assignee) => {
    void act.call({ id: row.id, action, ...(assignee ? { assignee } : {}) }).then(
      async (result) => {
        if (!result) {
          setMessage("");
          return;
        }
        // What the act leaves to the queue: a claim to release, or the ticket to start once it's workable (M.ORCH-T4047).
        const queued = result.release ? await release.call({ id: result.release }) : result.start ? await start.call({ id: result.start }) : undefined;
        setMessage(actResultText(result, queued?.message));
      },
      (error: unknown) => {
        setMessage(error instanceof Error ? error.message : String(error));
      },
    );
  };
  const onClose = () => {
    navigateTo("/");
  };
  return (
    <Modal
      open
      onClose={onClose}
      title={inbox?.title ?? "Inbox"}
      size="lg"
      footer={
        <Button variant="primary" onClick={onClose}>
          Close
        </Button>
      }
    >
      <div className="orch-inbox" data-testid="inbox">
        {message ? <p className="orch-inbox__message" role="status">{message}</p> : null}
        <ListView
          className="orch-inbox__list"
          label="Waiting on you"
          items={rows}
          getKey={(row) => row.key}
          getLabel={(row) => row.accessibleName}
          renderItem={(row) => <InboxCard row={row} onAct={onAct} />}
          rowHeight={120}
          measureRows
          selectionMode="none"
          emptyText="Nothing is waiting on you."
        />
      </div>
    </Modal>
  );
}
