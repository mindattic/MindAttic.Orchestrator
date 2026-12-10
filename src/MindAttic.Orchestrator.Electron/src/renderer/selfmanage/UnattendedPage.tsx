import { Badge, Card, EmptyState } from "@mindattic/electron-react";
import { host } from "../host";
import { useNow } from "../live/LiveActivity";
import { nodeLine } from "../live/live";
import { PacingPanel } from "../pacing/PacingPanel";
import { TicketText } from "../shared/TicketLink";
import "../people/people.css";
import { GuardPanel } from "./GuardPanel";
import { admissionBadge, resumeText, stateBadge } from "./unattended";

/** Each login's unattended state and, when something times it, the countdown to its resume, ticking on this machine's clock. */
function LoginStates() {
  const unattended = host.useHostState("unattended");
  const nowMs = useNow(15_000);
  return (
    <Card title="Logins" data-testid="unattended-logins">
      {!unattended ? (
        <span className="orch-people__muted">Waiting for UiHost&apos;s unattended state.</span>
      ) : unattended.logins.length === 0 ? (
        <span className="orch-people__muted">No login is listed.</span>
      ) : (
        unattended.logins.map((login) => {
          const badge = stateBadge(login.state);
          const resume = resumeText(login.until, nowMs);
          return (
            <div key={login.email} className="orch-people__row" data-testid="unattended-login">
              <div className="orch-people__who">
                <span className="orch-people__name">
                  {login.name}{" "}
                  <Badge kind={badge.kind} data-testid="unattended-state">
                    {badge.label}
                  </Badge>
                </span>
                <span className="orch-people__facts">{login.line}</span>
                {resume ? (
                  <span className="orch-people__facts" data-testid="unattended-resume">
                    {resume}
                  </span>
                ) : null}
              </div>
            </div>
          );
        })
      )}
    </Card>
  );
}

/** Each mesh node's admission: the memory level it admits work at and how many more subagents fit there. */
function NodeAdmission() {
  const stats = host.useHostState("hostStats");
  return (
    <Card title="Admission" data-testid="unattended-nodes">
      {!stats ? (
        <span className="orch-people__muted">Waiting for UiHost&apos;s host stats.</span>
      ) : stats.nodes.length === 0 ? (
        <span className="orch-people__muted">No node has reported yet.</span>
      ) : (
        stats.nodes.map((node) => {
          const badge = admissionBadge(node.admissionLevel);
          return (
            <div key={node.machine} className="orch-people__row" data-testid="unattended-node">
              <div className="orch-people__who">
                <span className="orch-people__name">
                  {node.machine} <Badge kind={badge.kind}>{badge.label}</Badge>
                </span>
                <span className="orch-people__facts">{nodeLine(node)}</span>
              </div>
            </div>
          );
        })
      )}
    </Card>
  );
}

/**
 * panel/unattended (M.ORCH-T3933): unattended running on one page. Each login's state and resume countdown (the unattended
 * slice), each node's admission (hostStats), the memory guard (GuardPanel) and the pacing controls with Pause all and Resume
 * all (PacingPanel). The mesh capacity panel has its place here once M.ORCH-T3776 builds it.
 */
export function UnattendedPage() {
  const unattended = host.useHostState("unattended");
  const guard = host.useHostState("guard");
  if (!unattended && !guard)
    return <EmptyState title="Unattended" description="Waiting for UiHost's unattended and guard state." />;
  return (
    <div className="orch-people" data-testid="unattended-page">
      <LoginStates />
      <NodeAdmission />
      <Card title="Memory guard">
        <GuardPanel />
      </Card>
      <Card title="Pacing and allocation">
        <PacingPanel />
      </Card>
      <Card title="Mesh capacity" data-testid="unattended-capacity">
        <span className="orch-people__muted">
          <TicketText text="No capacity slice yet: the mesh capacity panel lands with M.ORCH-T3776." />
        </span>
      </Card>
    </div>
  );
}
