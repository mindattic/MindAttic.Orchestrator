import type { CSSProperties } from "react";
import { openRoute } from "../app/routes";
import { host } from "../host";
import { workingTip, workingView, type TicketWorker } from "./working";

/** A worked leaf's badge: its CLI tab's title in its login's colour and the node it runs on; a click opens that CLI in Code. */
export function WorkingBadge({ worker }: { readonly worker: TicketWorker }) {
  const view = workingView(worker, host.useHostState("sidebar"), host.useHostState("logins"));
  const colour = { "--orch-login-colour": view.colour ?? "var(--ma-muted)" } as CSSProperties;
  const route = view.route;
  return (
    <button
      type="button"
      className="orch-ticket-working"
      style={colour}
      title={workingTip(view)}
      disabled={!route}
      onClick={(event) => {
        event.stopPropagation();
        if (route) openRoute(route);
      }}
    >
      <span className="orch-ticket-working__colour" aria-hidden />
      <span className="orch-ticket-working__title">{view.title}</span>
      {view.node && <span className="orch-ticket-working__node">{view.node}</span>}
    </button>
  );
}
