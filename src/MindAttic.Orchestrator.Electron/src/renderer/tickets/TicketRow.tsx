import { Badge, ProgressBar } from "@mindattic/electron-react";
import { WorkingBadge } from "./WorkingBadge";
import {
  isContainer,
  leafStateOf,
  type LeafState,
  type TicketRowData,
  type TicketTreeNode,
  type TicketTreeRepo,
} from "./ticketNodes";

const levelGlyphs: Readonly<Record<string, string>> = { epic: "E", feature: "F", story: "S", task: "T" };

const leafBadges: Readonly<Record<LeafState, { kind: "busy" | "bad" | "good"; text: string }>> = {
  working: { kind: "busy", text: "working" },
  blocked: { kind: "bad", text: "blocked" },
  ready: { kind: "good", text: "ready" },
};

function Progress({ done, of, label }: { readonly done: number; readonly of: number; readonly label: string }) {
  return (
    <span className="orch-ticket-row__progress" title={`${String(done)} of ${String(of)} tasks done`}>
      <ProgressBar value={done} max={Math.max(of, 1)} label={label} tone={of > 0 && done >= of ? "good" : "accent"} />
    </span>
  );
}

function RepoRow({ repo }: { readonly repo: TicketTreeRepo }) {
  return (
    <span className="orch-ticket-row orch-ticket-row--repo">
      <span className="orch-ticket-row__title">{repo.repo}</span>
      <span className="orch-ticket-row__meta">{repo.open} open</span>
      <Progress done={repo.leavesDone} of={repo.leaves} label={`${repo.repo} progress`} />
    </span>
  );
}

function TicketLine({ node }: { readonly node: TicketTreeNode }) {
  const level = node.level ?? "";
  const state = isContainer(node) ? undefined : leafStateOf(node);
  const badge = state ? leafBadges[state] : undefined;
  return (
    <span className="orch-ticket-row" data-level={level || undefined} data-status={node.status}>
      <span
        className={`orch-ticket-row__level orch-ticket-row__level--${level || "none"}`}
        title={level || "no level"}
        aria-label={level || "no level"}
      >
        {levelGlyphs[level] ?? "?"}
      </span>
      <span className="orch-ticket-row__id">{node.id}</span>
      <span className="orch-ticket-row__title" title={node.title}>
        {node.title}
      </span>
      <Badge kind={node.status === "open" ? "info" : "neutral"} dot={false}>
        {node.status}
      </Badge>
      {isContainer(node) ? (
        <Progress done={node.leavesDone} of={node.leaves} label={`${node.id} progress`} />
      ) : state === "working" && node.working ? (
        <WorkingBadge worker={node.working} />
      ) : badge ? (
        <Badge
          kind={badge.kind}
          title={state === "blocked" ? `Blocked by ${node.blockedBy.join(", ")}` : "Open, approved and unblocked"}
        >
          {badge.text}
        </Badge>
      ) : null}
    </span>
  );
}

/** One row of the ticket tree: a repo with its open count and progress, or a ticket with its level, id, title, status and progress or state. */
export function TicketRow({ data }: { readonly data: TicketRowData }) {
  return data.kind === "repo" ? <RepoRow repo={data.repo} /> : <TicketLine node={data.node} />;
}
