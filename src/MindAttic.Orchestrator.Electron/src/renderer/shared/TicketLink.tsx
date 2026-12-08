import type { MouseEvent } from "react";
import { openRoute } from "../app/routes";
import "../work/work.css";
import { ticketParts, ticketRoute } from "./ticketLinks";

/** A ticket id that opens it in the Tickets tab, as WPF's ids open Tickets Desktop; every place the Code tab shows one uses it. */
export function TicketLink({ id }: { readonly id: string }) {
  const open = (event: MouseEvent) => {
    event.stopPropagation();
    openRoute(ticketRoute(id));
  };
  return (
    <button type="button" className="orch-work__id" title={`Open ${id} in Tickets`} onClick={open}>
      {id}
    </button>
  );
}

/** `text` with every ticket id in it as a TicketLink. */
export function TicketText({ text }: { readonly text: string }) {
  return (
    <>{ticketParts(text).map((part, index) => (part.ticket ? <TicketLink key={index} id={part.text} /> : part.text))}</>
  );
}
