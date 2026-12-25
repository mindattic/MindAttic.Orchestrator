import { useMemo, useState } from "react";
import { ProgressBar } from "@mindattic/electron-react";
import { carryOut } from "../app/hostInstruction";
import { host } from "../host";
import { readPanelCollapsed, writePanelCollapsed } from "./panelLayout";
import { donePercent, milestoneLine, nearestFirst, repoPercent, repoTip, storiesLine } from "./stories";
import "./stories.css";

// Folded until opened: the saved mark is "unfolded", since a panel with none saved reads as not collapsed.
const UNFOLDED = "storiesUnfolded";

/**
 * The stories done over every repo (M.ORCH-T5591), under the Foreman: the percent opens the Roadmap in Tickets Desktop, and the
 * chevron unfolds each unfinished repo with its milestone, which opens the Roadmap at that repo.
 */
export function StoriesStrip() {
  const stories = host.useHostState("stories");
  const roadmap = host.useHostCall("cmd.roadmap.show");
  const [unfolded, setUnfolded] = useState(() => readPanelCollapsed(UNFOLDED));
  const repos = useMemo(() => nearestFirst(stories?.repos ?? []), [stories?.repos]);
  if (!stories?.read) return null;
  const percent = donePercent(stories.done, stories.total);
  const open = (repo?: string) => void roadmap.call(repo === undefined ? {} : { repo }).then(carryOut);
  const toggle = () => {
    writePanelCollapsed(UNFOLDED, !unfolded);
    setUnfolded(!unfolded);
  };
  return (
    <section className="orch-stories" aria-label="Stories">
      <div className="orch-stories__bar">
        <button
          type="button"
          className="orch-panel__chevron"
          onClick={toggle}
          aria-expanded={unfolded}
          aria-label={unfolded ? "Hide each repo's milestone" : "Show each repo's milestone"}
        >
          {unfolded ? "▾" : "▸"}
        </button>
        <button
          type="button"
          className="orch-stories__link"
          title="Open the unfinished stories in Tickets"
          onClick={() => {
            open();
          }}
        >
          {`Stories ${String(percent)}% done`}
        </button>
      </div>
      <ProgressBar value={percent} tone={percent >= 100 ? "good" : "accent"} label="Stories done" />
      <div className="orch-stories__line">{storiesLine(stories)}</div>
      {unfolded && (
        <ul className="orch-stories__repos ma-scroll" aria-label="Repos, nearest their milestone first">
          {repos.map((row) => (
            <li key={row.repo}>
              <button
                type="button"
                className="orch-stories__repo"
                title={repoTip(row)}
                onClick={() => {
                  open(row.repo);
                }}
              >
                <span className="orch-stories__name">{row.repo}</span>
                <span className="orch-stories__percent">{`${String(repoPercent(row))}%`}</span>
                <span className="orch-stories__milestone">{milestoneLine(row)}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
