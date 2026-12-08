import { Button, Card, EmptyState, Modal, ProgressBar } from "@mindattic/electron-react";
import { navigateTo } from "@mindattic/electron-shell";
import { carryOut } from "../app/hostInstruction";
import { host } from "../host";
import { doneTone, roadmapLabel, type PlanRow, type PlansSlice } from "./plans";

/** The Roadmap entry: its label with the done share, a bar of it, and a button that opens the Roadmap in Tickets Desktop. */
export function RoadmapEntry({ fraction }: { readonly fraction: number | null }) {
  const show = host.useHostCall("cmd.roadmap.show");
  const label = roadmapLabel(fraction);
  return (
    <div className="orch-roadmap" data-testid="roadmap-entry">
      <Button onClick={() => void show.call({}).then(carryOut)} label={`Open the ${label} in Tickets Desktop`}>
        {label}
      </Button>
      {fraction !== null && <ProgressBar className="orch-roadmap__bar" value={fraction * 100} tone={doneTone(fraction)} label={label} />}
    </div>
  );
}

/** One saved plan as WPF's plan card: its title opens the file, Show in folder reveals it, then where, status and summary. */
export function PlanCard({ row, onOpen, onReveal }: { readonly row: PlanRow; readonly onOpen?: () => void; readonly onReveal?: () => void }) {
  return (
    <Card
      aria-label={row.accessibleName}
      title={
        <button type="button" className="orch-plan__title" onClick={onOpen} aria-label={`Open the plan: ${row.title}`}>
          {row.title}
        </button>
      }
      actions={
        <Button onClick={onReveal} title={row.path} aria-label={`Show in folder: ${row.title}`}>
          Show in folder
        </Button>
      }
    >
      <div className="orch-plan__where">{row.where}</div>
      {row.status && (
        <div className="orch-plan__status">
          <strong>Status</strong> {row.status}
        </div>
      )}
      {row.summary && <div className="orch-plan__summary">{row.summary}</div>}
    </Card>
  );
}

/** The saved plans newest first, or the slice's empty line. */
export function PlansList({ plans, onOpen, onReveal }: {
  readonly plans: PlansSlice;
  readonly onOpen?: (row: PlanRow) => void;
  readonly onReveal?: (row: PlanRow) => void;
}) {
  if (plans.rows.length === 0) return <p className="orch-plan__empty">{plans.emptyText}</p>;
  return (
    <div className="orch-plans" role="list" aria-label="Saved plans">
      {plans.rows.map((row) => (
        <div role="listitem" key={row.key}>
          <PlanCard row={row} onOpen={() => onOpen?.(row)} onReveal={() => onReveal?.(row)} />
        </div>
      ))}
    </div>
  );
}

/**
 * panel/plans: WPF's Plans modal over the plans slice, with the Roadmap entry above the list. Close, Esc and the backdrop run
 * cmd.plans.close (the list's open state is shared across the mesh) and go back to the home page.
 */
export function PlansModal() {
  const plans = host.useHostState("plans");
  const open = host.useHostCall("cmd.plans.open");
  const reveal = host.useHostCall("cmd.plans.reveal");
  const close = host.useHostCall("cmd.plans.close");
  const onClose = () => {
    if (plans?.isOpen) void close.call({});
    navigateTo("/");
  };
  return (
    <Modal
      open
      size="md"
      title={plans?.title ?? "Plans"}
      onClose={onClose}
      footer={
        <Button variant="primary" onClick={onClose}>
          Close
        </Button>
      }
    >
      {plans ? (
        <div className="orch-plans-modal" data-testid="plans-modal">
          <RoadmapEntry fraction={plans.roadmapFraction} />
          <PlansList
            plans={plans}
            onOpen={(row) => void open.call({ path: row.path }).then(carryOut)}
            onReveal={(row) => void reveal.call({ path: row.path }).then(carryOut)}
          />
        </div>
      ) : (
        <EmptyState title="Plans" description="Connecting to the backend..." />
      )}
    </Modal>
  );
}
