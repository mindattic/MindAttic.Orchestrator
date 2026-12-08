import { Badge, Card, EmptyState, ProgressBar } from "@mindattic/electron-react";
import { host } from "../host";
import { RoadmapEntry } from "./PlansModal";
import { doneTone, percent, phaseLine, statusKind, type PhaseEpic, type PhaseRow, type PhasesSlice } from "./plans";

function EpicRow({ epic }: { readonly epic: PhaseEpic }) {
  return (
    <li className="orch-epic" data-testid="phase-epic">
      <span className="orch-epic__id">{epic.id}</span>
      <span className="orch-epic__name">{epic.name}</span>
      <Badge kind={statusKind(epic.status)}>{epic.status}</Badge>
      <span className="orch-epic__who">{epic.who ?? ""}</span>
      <ProgressBar className="orch-epic__bar" value={epic.fraction * 100} tone={doneTone(epic.fraction)} label={`${epic.name} ${percent(epic.fraction)} done`} />
      <span className="orch-epic__pct">{percent(epic.fraction)}</span>
    </li>
  );
}

/** One repo's phase: its active milestone, checks, done share, open tasks and top-level tickets. */
export function PhaseCard({ phase }: { readonly phase: PhaseRow }) {
  return (
    <Card title={phase.repo} subtitle={phase.milestone ?? "No active milestone"} actions={<span className="orch-phase__pct">{percent(phase.fraction)}</span>}>
      <ProgressBar value={phase.fraction * 100} tone={doneTone(phase.fraction)} label={`${phase.repo} ${percent(phase.fraction)} done`} />
      <div className="orch-phase__line">{phaseLine(phase)}</div>
      {phase.epics.length > 0 && <ul className="orch-epics">{phase.epics.map((epic) => <EpicRow key={epic.id} epic={epic} />)}</ul>}
    </Card>
  );
}

/** The phases view over a phases slice: the Roadmap entry, then each repo's phase in portfolio order. */
export function PhasesList({ phases }: { readonly phases: PhasesSlice }) {
  return (
    <div className="orch-phases" data-testid="phases-view">
      <RoadmapEntry fraction={phases.phases.length > 0 ? phases.fraction : null} />
      {phases.phases.length === 0 ? (
        <p className="orch-plan__empty">The Roadmap hasn&apos;t been read yet.</p>
      ) : (
        phases.phases.map((phase) => <PhaseCard key={phase.repo} phase={phase} />)
      )}
    </div>
  );
}

/** panel/phases: the phases slice (the Roadmap's repos as phases, Core's PlansModel.PhasesOf). */
export function PhasesView() {
  const phases = host.useHostState("phases");
  return phases ? <PhasesList phases={phases} /> : <EmptyState title="Phases" description="Connecting to the backend..." />;
}
