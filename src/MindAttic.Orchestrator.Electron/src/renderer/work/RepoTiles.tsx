import { Badge, Button, Card, EmptyState, Textbox } from "@mindattic/electron-react";
import { useState } from "react";
import { host } from "../host";
import { TicketLink } from "./TicketLink";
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

/** Why a queue row's Start and Release wait: they have no command Electron can send yet. */
const QUEUE_ACTIONS_TIP = "Runs in the WPF dashboard for now: it has no command Electron can send yet (M.ORCH-T4047)";

function QueueRow({ row }: { readonly row: QueueRowEntry }) {
  return (
    <li className={row.isAssigned ? "orch-work__row orch-work__row--dim" : "orch-work__row"} title={row.reason || undefined} data-testid="queue-row">
      <span className="orch-work__rank">{row.rank}</span>
      <TicketLink id={row.id} />
      <span className="orch-work__repo">{row.repo}</span>
      {row.isNext && <Badge kind="info">Next</Badge>}
      <span className="orch-work__line">{row.reason}</span>
      <span className="orch-work__note">{row.status}</span>
      <Button disabled title={QUEUE_ACTIONS_TIP}>Start</Button>
      <Button disabled title={QUEUE_ACTIONS_TIP}>Release</Button>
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
        {queue.length === 0 ? <p className="orch-work__empty">The queue is empty.</p> : <ul className="orch-work__list">{queue.map((row) => <QueueRow key={row.id} row={row} />)}</ul>}
      </section>
    </div>
  );
}

/** panel/repos: WPF's Repos view and queue from the repos slice. */
export function RepoTiles() {
  const slice = host.useHostState("repos");
  return slice ? <ReposView slice={slice} /> : <EmptyState title="Repos" description="Connecting to the backend..." />;
}
