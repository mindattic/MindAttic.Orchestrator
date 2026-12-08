import { openRoute } from "../app/routes";

/** A ticket id that opens it in the Tickets area, as WPF's ids open Tickets Desktop. */
export function TicketLink({ id }: { readonly id: string }) {
  return (
    <button type="button" className="orch-work__id" title={`Open ${id} in Tickets`} onClick={() => { openRoute({ kind: "tickets", id }); }}>
      {id}
    </button>
  );
}
