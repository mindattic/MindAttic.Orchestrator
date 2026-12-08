import { Badge, Button, Card, EmptyState, Textbox } from "@mindattic/electron-react";
import { useState } from "react";
import { host } from "../host";
import { TicketLink } from "../shared/TicketLink";
import { filterRepos, openText, queueInOrder, repoTone, type QueueRowEntry, type ReposSlice, type RepoTileEntry } from "./work";
import "./work.css";

function RepoTile({ tile, selected, onSelect }: { readonly tile: RepoTileEntry; readonly selected: boolean; readonly onSelect: () => void }) {
  return (
    <Card
      className={`orch-repo-tile orch-repo-tile--${repoTone(tile)}`}
      title={tile.name}
      subtitle={tile.subtitle}
      selected={selected}
      actions={<span className="orch-work__note">{tile.tokensText}</span>}
      role="button"
      tabIndex={0}
      aria-pressed={selected}
      onClick={onSelect}
      onKeyDown={(event) => {
        if (event.key === "Enter" || event.key === " ") {
          event.preventDefault();
          onSelect();
        }
      }}
      data-testid="repo-tile"
    >
      <span className="orch-repo-tile__state">{tile.stateLabel}</span>
      <span className="orch-work__note">{openText(tile.openTickets)}</span>
    </Card>
  );
}

/** A queue row's Start or Release: sent to Core (cmd.queue.start, cmd.queue.release), its line said above the rows. */
type QueueAct = (action: "start" | "release", id: string) => void;

function QueueRow({ row, busy, onAct }: { readonly row: QueueRowEntry; readonly busy: boolean; readonly onAct: QueueAct }) {
  return (
    <li className={row.isAssigned ? "orch-work__row orch-work__row--dim" : "orch-work__row"} title={row.reason || undefined} data-testid="queue-row">
      <span className="orch-work__rank">{row.rank}</span>
      <TicketLink id={row.id} />
      <span className="orch-work__repo">{row.repo}</span>
      {row.isNext && <Badge kind="info">Next</Badge>}
      <span className="orch-work__line">{row.reason}</span>
      <span className="orch-work__note">{row.status}</span>
      <Button disabled={row.isAssigned || busy} title="Open a CLI on it in its repo's own checkout on main" onClick={() => { onAct("start", row.id); }}>
        Start
      </Button>
      <Button disabled={!row.isAssigned || busy} title="Hand its claim back to the queue" onClick={() => { onAct("release", row.id); }}>
        Release
      </Button>
    </li>
  );
}

/** The Repos view over a repos slice: every repo's tile (search by name or headline), the chosen one's headline, then the queue. */
export function ReposView({ slice }: { readonly slice: ReposSlice }) {
  const [search, setSearch] = useState("");
  const [chosen, setChosen] = useState<string | undefined>(undefined);
  const tiles = filterRepos(slice.repos, search);
  const detail = slice.repos.find((repo) => repo.name === chosen);
  const queue = queueInOrder(slice.queue);
  const start = host.useHostCall("cmd.queue.start");
  const release = host.useHostCall("cmd.queue.release");
  const [busy, setBusy] = useState<string | undefined>(undefined);
  const [message, setMessage] = useState("");
  const onAct: QueueAct = (action, id) => {
    setBusy(id);
    setMessage(action === "start" ? `Starting ${id}…` : "");
    void (action === "start" ? start.call({ id }) : release.call({ id }))
      .then(
        (result) => { setMessage(result?.message ?? ""); },
        (error: unknown) => { setMessage(error instanceof Error ? error.message : String(error)); },
      )
      .finally(() => { setBusy(undefined); });
  };
  return (
    <div className="orch-work" data-testid="repos-view">
      <Textbox aria-label="Search repos" placeholder="Search repos" value={search} onChange={(event) => { setSearch(event.target.value); }} />
      {tiles.length === 0 ? (
        <p className="orch-work__empty">{slice.repos.length === 0 ? "No repos yet." : "No repo matches."}</p>
      ) : (
        <div className="orch-repo-tiles">
          {tiles.map((tile) => (
            <RepoTile key={tile.name} tile={tile} selected={tile.name === chosen} onSelect={() => { setChosen(tile.name === chosen ? undefined : tile.name); }} />
          ))}
        </div>
      )}
      {detail && <p className="orch-repo-tile__headline">{detail.headline}</p>}
      <section className="orch-work__group" aria-label="Queue">
        <h3 className="orch-work__heading">Queue</h3>
        {message && <p className="orch-work__note" role="status">{message}</p>}
        {queue.length === 0 ? (
          <p className="orch-work__empty">The queue is empty.</p>
        ) : (
          <ul className="orch-work__list">{queue.map((row) => <QueueRow key={row.id} row={row} busy={busy === row.id} onAct={onAct} />)}</ul>
        )}
      </section>
    </div>
  );
}

/** panel/repos: WPF's Repos view and queue from the repos slice. */
export function RepoTiles() {
  const slice = host.useHostState("repos");
  return slice ? <ReposView slice={slice} /> : <EmptyState title="Repos" description="Connecting to the backend..." />;
}
