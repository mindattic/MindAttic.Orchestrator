import { Badge, EmptyState, Select, Tabs } from "@mindattic/electron-react";
import { useState } from "react";
import { host } from "../host";
import { TicketLink } from "../shared/TicketLink";
import { listLabel, roomKind, shownLogin, ticketLine, ticketNote, workLists, workOf, type AssignedSlice, type WorkTicket } from "./work";
import "./work.css";

function TicketRows({ tickets }: { readonly tickets: readonly WorkTicket[] }) {
  if (tickets.length === 0) return <p className="orch-work__empty">Nothing here.</p>;
  return (
    <ul className="orch-work__list">
      {tickets.map((ticket) => (
        <li key={ticket.id} className="orch-work__row" data-testid="work-ticket">
          <TicketLink id={ticket.id} />
          <span className="orch-work__repo">{ticket.repo}</span>
          <span className="orch-work__line">{ticketLine(ticket)}</span>
          <span className="orch-work__note">{ticketNote(ticket)}</span>
        </li>
      ))}
    </ul>
  );
}

/** The Assigned work view over an assigned slice: the people who can take work with their room, then one login's lists. */
export function AssignedView({ slice, login, onLoginChange }: { readonly slice: AssignedSlice; readonly login: string | undefined; readonly onLoginChange: (login: string) => void }) {
  const shown = shownLogin(slice, login);
  const work = workOf(slice, shown);
  return (
    <div className="orch-work" data-testid="assigned-view">
      {slice.people.length > 0 && (
        <ul className="orch-work__people" aria-label="Assigned to">
          {slice.people.map((person) => (
            <li key={person.email ?? ""} className="orch-work__person" title={person.outOfRoom ?? undefined}>
              <span>{person.name}</span>
              {person.trailing && <span className="orch-work__note">{person.trailing}</span>}
              <Badge kind={roomKind(person.room)}>{person.roomLabel}</Badge>
            </li>
          ))}
        </ul>
      )}
      {slice.logins.length > 1 && (
        <Select
          aria-label="Login"
          options={slice.logins.map((entry) => ({ value: entry.login, label: entry.login }))}
          value={shown ?? null}
          onValueChange={onLoginChange}
        />
      )}
      {work ? (
        <Tabs
          label="Work lists"
          items={workLists.map((list) => ({ key: list.key, label: listLabel(list.label, work[list.key].length), content: <TicketRows tickets={work[list.key]} /> }))}
        />
      ) : (
        <EmptyState title="No assigned work" description="No login has work to show yet." />
      )}
    </div>
  );
}

/** panel/assigned: WPF's Assigned work panel from the assigned slice. */
export function AssignedPanel() {
  const slice = host.useHostState("assigned");
  const [login, setLogin] = useState<string | undefined>(undefined);
  if (!slice) return <EmptyState title="Assigned work" description="Connecting to the backend..." />;
  return <AssignedView slice={slice} login={login} onLoginChange={setLogin} />;
}
