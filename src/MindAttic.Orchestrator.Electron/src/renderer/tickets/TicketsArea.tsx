import type { PageProps } from "@mindattic/electron-shell";
import { useEffect, useRef, useState } from "react";
import { parseRoute } from "../../shared/deeplink";
import { openRoute } from "../app/routes";
import { host } from "../host";
import { TicketFilters } from "./TicketFilters";
import { TicketTree } from "./TicketTree";
import { expandedKeysOf, noTicketFilter, revealPath, ticketKeyOf, ticketKeys, type TicketFilter } from "./ticketNodes";
import "./tickets.css";

/**
 * The Tickets area (tickets and tickets/{id}): the filters over the ticket hierarchy tree. tickets/{id} selects that
 * ticket and expands its repo and ancestors to reveal it, once the slice holds it.
 */
export function TicketsArea({ params }: PageProps) {
  const slice = host.useHostState("ticketTree");
  const expand = host.useHostCall("cmd.tickets.expand");
  const [filter, setFilter] = useState<TicketFilter>(noTicketFilter);
  const asked = useRef(new Set<string>());
  const id = params.id;

  useEffect(() => {
    if (!id) return;
    const path = revealPath(slice, id);
    if (!path) return;
    const open = expandedKeysOf(slice);
    path.forEach((step, index) => {
      const key = index === 0 ? ticketKeys.repo(step) : ticketKeys.ticket(step);
      if (open.has(key) || asked.current.has(key)) return;
      asked.current.add(key);
      void expand.call({ id: step });
    });
  }, [id, slice, expand]);

  const selectedKey = id ? ticketKeyOf(slice, id) : undefined;

  const onFind = (text: string) => {
    const route = parseRoute(`/tickets/${text.trim()}`);
    if (route?.kind === "tickets" && route.id) openRoute(route);
  };

  return (
    <div className="orch-tickets">
      <TicketFilters slice={slice} filter={filter} onChange={setFilter} onFind={onFind} />
      {id && slice && !selectedKey ? <p className="orch-tickets__note">{id} isn&apos;t in the loaded tree yet: expand its repo to find it.</p> : null}
      <TicketTree slice={slice} filter={filter} selectedKey={selectedKey} onOpen={(ticket) => { openRoute({ kind: "tickets", id: ticket }); }} />
    </div>
  );
}
