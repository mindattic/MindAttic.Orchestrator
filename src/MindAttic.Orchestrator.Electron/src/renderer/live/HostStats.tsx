import { Badge, Card, EmptyState, ProgressBar } from "@mindattic/electron-react";
import { Sparkline } from "@mindattic/electron-react/rich";
import { useState } from "react";
import { host } from "../host";
import {
  appendHistory,
  bandTone,
  cpuThresholds,
  driveFreeText,
  driveLabel,
  nodeLine,
  nodeRamUsed,
  ramReadout,
  ramThresholds,
  resourceMessages,
  type HostStatsSlice,
  type NodeHistory,
  type NodeHostStats,
  type NodeTrend,
} from "./live";

const percentText = (value: number) => `${value.toFixed(0)}%`;

/** One bar row of the Resources block: a label, a bar in its band's tone and the text after it. */
export function BarRow({ label, used, text, textTone = "muted", title }: {
  readonly label: string;
  readonly used: number | null;
  readonly text: string;
  readonly textTone?: "muted" | "warn" | "bad";
  readonly title: string;
}) {
  return (
    <div className="orch-host__row" title={title} data-testid="host-bar">
      <span className="orch-host__label">{label}</span>
      <ProgressBar value={Math.max(0, used ?? 0)} tone={bandTone(used)} label={`${label} used`} />
      <span className={`orch-host__text orch-host__text--${textTone}`}>{text}</span>
    </div>
  );
}

/** This machine's Resources, as WPF's HostStatsBars: each drive, then RAM with the memory guard's tone, then the messages line. */
export function ResourcesCard({ stats }: { readonly stats: HostStatsSlice }) {
  const ram = ramReadout(stats);
  const messages = resourceMessages(stats);
  return (
    <Card title="Resources" aria-label="This machine's disk and RAM use">
      {stats.drives.map((drive) => (
        <BarRow key={drive.root} label={driveLabel(drive)} used={drive.usedPercent} text={driveFreeText(drive)} title={`Free space on ${driveLabel(drive)}`} />
      ))}
      <BarRow label="RAM" used={stats.ramUsedPercent} text={ram.text} textTone={ram.tone} title={stats.memory?.why ?? "RAM"} />
      {(messages.warn || messages.bad) && (
        <div className="orch-host__messages" aria-live="polite">
          {messages.warn && <span className="orch-host__text--warn">{messages.warn}</span>}
          {messages.warn && messages.bad && <span className="orch-host__text--muted"> · </span>}
          {messages.bad && <span className="orch-host__text--bad">{messages.bad}</span>}
        </div>
      )}
      <div className="orch-host__flags">
        {stats.allocatePaused && <Badge kind="warn">/allocate paused</Badge>}
        {stats.connectedMembers.length > 0 && <span className="orch-host__text--muted">Connected: {stats.connectedMembers.join(", ")}</span>}
      </div>
    </Card>
  );
}

/** One mesh node's capacity: its RAM and CPU now and their trend, the memory guard's lines marked on the RAM chart. */
export function NodeCard({ node, trend, stats }: { readonly node: NodeHostStats; readonly trend: NodeTrend | undefined; readonly stats: HostStatsSlice }) {
  const ramUsed = nodeRamUsed(node);
  const lines = stats.memory?.lines;
  return (
    <Card
      data-testid="host-node"
      title={node.machine}
      subtitle={nodeLine(node)}
      actions={node.admissionLevel && node.admissionLevel !== "ok" ? <Badge kind={node.admissionLevel === "tight" ? "warn" : "bad"}>{node.admissionLevel}</Badge> : undefined}
    >
      <div className="orch-host__trend">
        <span className="orch-host__label">RAM</span>
        <Sparkline values={trend?.ram ?? [ramUsed]} label={`${node.machine} RAM used`} yMin={0} yMax={100} height={36}
          thresholds={ramThresholds(node, lines)} formatValue={percentText} color={ramUsed !== null && ramUsed >= 67 ? "warn" : "accent"} />
        <span className="orch-host__text">{ramUsed === null ? "—" : percentText(ramUsed)}</span>
      </div>
      <div className="orch-host__trend">
        <span className="orch-host__label">CPU</span>
        <Sparkline values={trend?.cpu ?? [node.cpuPercent]} label={`${node.machine} CPU`} yMin={0} yMax={100} height={36}
          thresholds={cpuThresholds} formatValue={percentText} />
        <span className="orch-host__text">{node.cpuPercent === null ? "—" : percentText(node.cpuPercent)}</span>
      </div>
    </Card>
  );
}

/** Each node's readings since the panel opened, extended whenever the slice brings a new measurement. */
function useNodeHistory(nodes: readonly NodeHostStats[] | undefined): NodeHistory {
  const [state, setState] = useState<{ nodes: readonly NodeHostStats[] | undefined; history: NodeHistory }>({ nodes: undefined, history: {} });
  if (nodes && nodes !== state.nodes) {
    const history = appendHistory(state.history, nodes);
    setState({ nodes, history });
    return history;
  }
  return state.history;
}

/** panel/hostStats: this machine's Resources and every mesh node's capacity (the hostStats slice). */
export function HostStats() {
  const stats = host.useHostState("hostStats");
  const history = useNodeHistory(stats?.nodes);
  if (!stats) return <EmptyState title="Host stats" description="Connecting to the backend..." />;
  return (
    <div className="orch-host" data-testid="host-stats">
      <ResourcesCard stats={stats} />
      {stats.nodes.map((node) => (
        <NodeCard key={node.machine} node={node} trend={history[node.machine]} stats={stats} />
      ))}
    </div>
  );
}
