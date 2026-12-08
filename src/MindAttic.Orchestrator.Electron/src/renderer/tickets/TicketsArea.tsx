import { Radio, RadioGroup, Select } from "@mindattic/electron-react";
import type { PageProps } from "@mindattic/electron-shell";
import { useEffect, useRef, useState } from "react";
import { parseRoute } from "../../shared/deeplink";
import { openRoute } from "../app/routes";
import { host } from "../host";
import { TicketFilters } from "./TicketFilters";
import { TicketMap } from "./TicketMap";
import { TicketTree } from "./TicketTree";
import { parseTicketView, ticketViewKey, type MapSize, type TicketView } from "./mapLayout";
import {
  expandedKeysOf,
  GLOBAL_LOGIN,
  noTicketFilter,
  revealNote,
  revealPath,
  ticketKeyOf,
  ticketKeys,
  type TicketFilter,
} from "./ticketNodes";
import "./tickets.css";

function readView(): TicketView {
  try {
    return parseTicketView(localStorage.getItem(ticketViewKey(GLOBAL_LOGIN)));
  } catch {
    return parseTicketView(null);
  }
}

function keepView(view: TicketView): void {
  try {
    localStorage.setItem(ticketViewKey(GLOBAL_LOGIN), JSON.stringify(view));
  } catch {
    // Kept for this run only.
  }
}

/**
 * The Tickets area (tickets and tickets/{id}): the filters over the ticket hierarchy as a tree or a map, the choice kept
 * on this machine for the expansion's login (M.ORCH-T3917). tickets/{id} selects that
 * ticket and expands its repo and ancestors to reveal it; one the slice doesn't hold yet is revealed through cmd.tickets.reveal,
 * which expands its path in Core so the slice loads it (M.ORCH-T4062).
 */
export function TicketsArea({ params }: PageProps) {
  const slice = host.useHostState("ticketTree");
  const { call: expand } = host.useHostCall("cmd.tickets.expand");
  const { call: reveal } = host.useHostCall("cmd.tickets.reveal");
  const [found, setFound] = useState<ReadonlyMap<string, string | null>>(new Map());
  const [filter, setFilter] = useState<TicketFilter>(noTicketFilter);
  const [view, setView] = useState<TicketView>(readView);
  const asked = useRef(new Set<string>());
  const id = params.id;

  useEffect(() => {
    if (!id) return;
    const path = revealPath(slice, id);
    if (!path) {
      const key = `reveal:${id.toUpperCase()}`;
      if (!slice || asked.current.has(key)) return;
      asked.current.add(key);
      void reveal({ id }).then((answer) => {
        if (answer !== undefined) setFound((was) => new Map([...was, [id.toUpperCase(), answer?.repo ?? null]]));
      });
      return;
    }
    const open = expandedKeysOf(slice);
    path.forEach((step, index) => {
      const key = index === 0 ? ticketKeys.repo(step) : ticketKeys.ticket(step);
      if (open.has(key) || asked.current.has(key)) return;
      asked.current.add(key);
      void expand({ id: step });
    });
  }, [id, slice, expand, reveal]);

  const selectedKey = id ? ticketKeyOf(slice, id) : undefined;

  const onFind = (text: string) => {
    const route = parseRoute(`/tickets/${text.trim()}`);
    if (route?.kind === "tickets" && route.id) openRoute(route);
  };

  const changeView = (next: TicketView) => {
    setView(next);
    keepView(next);
  };

  return (
    <div className="orch-tickets">
      <div className="orch-tickets__bar">
        <TicketFilters slice={slice} filter={filter} onChange={setFilter} onFind={onFind} />
        <RadioGroup
          aria-label="Tickets view"
          orientation="horizontal"
          value={view.view}
          onValueChange={(next) => {
            changeView({ ...view, view: next === "map" ? "map" : "tree" });
          }}
        >
          <Radio value="tree">Tree</Radio>
          <Radio value="map">Map</Radio>
        </RadioGroup>
        {view.view === "map" ? (
          <Select
            aria-label="Map size by"
            options={[
              { value: "leaves", label: "Sized by leaves" },
              { value: "estimate", label: "Sized by estimate" },
            ]}
            value={view.size}
            onValueChange={(size) => {
              changeView({ ...view, size: size as MapSize });
            }}
          />
        ) : null}
      </div>
      {id && slice && !selectedKey ? (
        <p className="orch-tickets__note">
          {revealNote(id, found)}
        </p>
      ) : null}
      {view.view === "map" ? (
        <TicketMap
          slice={slice}
          filter={filter}
          size={view.size}
          selectedKey={selectedKey}
          onOpen={(ticket) => {
            openRoute({ kind: "tickets", id: ticket });
          }}
        />
      ) : (
        <TicketTree
          slice={slice}
          filter={filter}
          selectedKey={selectedKey}
          onOpen={(ticket) => {
            openRoute({ kind: "tickets", id: ticket });
          }}
        />
      )}
    </div>
  );
}
