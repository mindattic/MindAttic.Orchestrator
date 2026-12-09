import { Badge, Button, Card, EmptyState, FormRow, Textbox } from "@mindattic/electron-react";
import type { SettingsContribution } from "@mindattic/electron-shell";
import { useState } from "react";
import { host } from "../host";
import { TicketText } from "../shared/TicketLink";
import "../people/people.css";
import {
  actionTime,
  fitsText,
  holdAction,
  levelBadge,
  lineFields,
  readingText,
  thresholdParams,
  type GuardLines,
  type LineDrafts,
} from "./guard";

/** The guard's lines as text boxes: a box shows the line held until it is typed in, and Save sends only the changed ones. */
function Thresholds({ lines }: { readonly lines: GuardLines }) {
  const { call, loading, error } = host.useHostCall("cmd.guard.setThresholds");
  const [drafts, setDrafts] = useState<LineDrafts>({});
  const [problem, setProblem] = useState<string | undefined>(undefined);
  const save = async () => {
    const { params, problem: issue } = thresholdParams(lines, drafts);
    setProblem(issue);
    if (!params) return;
    if ((await call(params)) === true) setDrafts({});
    else setProblem("The lines weren't saved: one is outside its range.");
  };
  const shown = problem ?? error?.message;
  return (
    <Card
      title="Thresholds"
      data-testid="guard-thresholds"
      actions={
        <>
          <Button
            disabled={Object.keys(drafts).length === 0}
            onClick={() => {
              setDrafts({});
              setProblem(undefined);
            }}
          >
            Revert
          </Button>
          <Button variant="primary" busy={loading} onClick={() => void save()}>
            Save
          </Button>
        </>
      }
    >
      {lineFields.map((field) => (
        <FormRow key={field.name} label={`${field.label} (${field.unit})`}>
          <Textbox
            value={drafts[field.name] ?? String(lines[field.name])}
            onValueChange={(value) => {
              setDrafts((now) => ({ ...now, [field.name]: value }));
            }}
            aria-label={field.label}
            data-testid={`guard-line-${field.name}`}
          />
        </FormRow>
      ))}
      {shown ? (
        <p className="orch-people__error" role="alert">
          {shown}
        </p>
      ) : null}
    </Card>
  );
}

/**
 * The memory guard (M.ORCH-T3906), over Core's guard slice: its level and reading, what it holds back, its last actions in
 * this process, Reclaim now (cmd.guard.reclaim), Hold or Release new work (cmd.guard.hold, the master /allocate switch) and its
 * lines (cmd.guard.setThresholds). One component, shown in Settings > Self-management and at panel/guard, which the Flow
 * tab's strip links to.
 */
export function GuardPanel() {
  const guard = host.useHostState("guard");
  const reclaim = host.useHostCall("cmd.guard.reclaim");
  const holdCall = host.useHostCall("cmd.guard.hold");
  if (!guard) return <EmptyState title="Memory guard" description="Waiting for UiHost's guard state." />;
  const level = levelBadge(guard);
  const hold = holdAction(guard.heldByHand);
  const fits = fitsText(guard.fits);
  return (
    <div className="orch-people" data-testid="guard-panel">
      <div className="orch-people__row">
        <div className="orch-people__who">
          <span className="orch-people__name">
            Memory guard{" "}
            <Badge kind={level.kind} data-testid="guard-level">
              {level.label}
            </Badge>
          </span>
          <span className="orch-people__facts" data-testid="guard-reading">
            {readingText(guard.reading)}
            {fits ? ` · ${fits}` : ""}
          </span>
          {guard.why ? (
            <span className="orch-people__facts" data-testid="guard-why">
              {guard.why}
            </span>
          ) : null}
        </div>
        <Button
          disabled={holdCall.loading}
          onClick={() => void holdCall.call({ hold: hold.hold })}
          aria-label={`${hold.label}: the master /allocate switch`}
        >
          {hold.label}
        </Button>
        <Button
          busy={reclaim.loading}
          onClick={() => void reclaim.call({})}
          title="Run the guard's reclaim pass now"
          data-testid="guard-reclaim"
        >
          Reclaim now
        </Button>
      </div>
      <Card title="Held" data-testid="guard-held">
        {guard.held.length === 0 ? (
          <span className="orch-people__muted">Nothing is held.</span>
        ) : (
          guard.held.map((line, index) => (
            <div key={index}>
              <TicketText text={line} />
            </div>
          ))
        )}
      </Card>
      <Card title="Recent actions" data-testid="guard-actions">
        {guard.actions.length === 0 ? (
          <span className="orch-people__muted">The guard has done nothing since UiHost started.</span>
        ) : (
          guard.actions.map((action, index) => (
            <div key={`${action.atUtc}-${String(index)}`} className="orch-people__row">
              <span className="orch-people__muted">{actionTime(action.atUtc)}</span>
              <Badge kind="neutral">{action.kind}</Badge>
              <span>
                <TicketText text={action.text} />
              </span>
            </div>
          ))
        )}
      </Card>
      <Thresholds lines={guard.lines} />
    </div>
  );
}

/** Settings > Self-management (M.ORCH-T3906): the same panel as panel/guard. */
export const selfManageSettings: SettingsContribution = {
  id: "orchestrator.selfManage",
  title: "Self-management",
  description:
    "The memory guard: its level, what it holds back and what it did, with its lines. Reclaim now and Save act when you press them; nothing here changes on its own.",
  component: GuardPanel,
};
