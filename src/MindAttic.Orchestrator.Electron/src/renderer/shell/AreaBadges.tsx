import { Badge, type BadgeKind } from "@mindattic/electron-react";
import { healthTone, type FlowHealthState } from "../flow/flowLayout";
import { host } from "../host";
import type { InboxSlice } from "../notices/inbox";
import "./areaBadges.css";

/** How many tickets wait for the owner's approval: the inbox rows that can be approved (OwnerInbox's approval kind). */
export function approvalCount(inbox: Pick<InboxSlice, "rows"> | null | undefined): number {
  return inbox?.rows.filter((row) => row.canApprove).length ?? 0;
}

/** The Flow tab's badge kind from the worst grade anywhere: warn or bad, none while healthy, ungraded or absent. */
export function flowBadgeKind(health: Pick<FlowHealthState, "status"> | null | undefined): BadgeKind | null {
  switch (healthTone(health ? { grade: health.status } : null)) {
    case "warn":
      return "warn";
    case "bad":
      return "bad";
    default:
      return null;
  }
}

/** The Tickets tab's count of tickets waiting for the owner's approval, from the inbox slice; nothing at zero. */
export function TicketsAreaBadge() {
  const count = approvalCount(host.useHostState("inbox"));
  const tip = `${String(count)} ticket${count === 1 ? "" : "s"} waiting for approval`;
  return (
    <span className="orch-area-badge" title={count > 0 ? tip : undefined}>
      {count > 0 ? (
        <Badge kind="asking" dot={false} label={tip}>
          {count}
        </Badge>
      ) : null}
    </span>
  );
}

/** The Flow tab's dot in the worst health grade's colour, from the flow.health slice; nothing while healthy. */
export function FlowAreaBadge() {
  const health = host.useHostState("flow.health");
  const kind = flowBadgeKind(health);
  const tip = `Flow ${health?.status ?? ""}`;
  return (
    <span className="orch-area-badge" title={kind ? tip : undefined}>
      {kind ? <Badge kind={kind} label={tip} /> : null}
    </span>
  );
}
