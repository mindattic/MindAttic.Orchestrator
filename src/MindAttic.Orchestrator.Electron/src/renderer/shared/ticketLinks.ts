import type { OrchestratorRoute } from "../../shared/deeplink";

/** Where a ticket id shown in the Code tab goes: the Tickets tab on that ticket (tickets/{id}), not Tickets Desktop. */
export const ticketRoute = (id: string): OrchestratorRoute => ({ kind: "tickets", id: id.toUpperCase() });

/** A ticket id inside text, as the tickets CLI files them (Core's TicketsDesktop.IsTicketId), on word boundaries. */
const TICKET_IN_TEXT = /\b[A-Z][A-Z0-9]*(?:\.[A-Z0-9]+)*-T\d+\b/g;

/** `text` split into plain runs and ticket ids, in order; text with no id is one plain run. */
export function ticketParts(text: string): { readonly text: string; readonly ticket: boolean }[] {
  const parts: { text: string; ticket: boolean }[] = [];
  let at = 0;
  for (const match of text.matchAll(TICKET_IN_TEXT)) {
    if (match.index > at) parts.push({ text: text.slice(at, match.index), ticket: false });
    parts.push({ text: match[0], ticket: true });
    at = match.index + match[0].length;
  }
  if (at < text.length || parts.length === 0) parts.push({ text: text.slice(at), ticket: false });
  return parts;
}
