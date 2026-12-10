import { Button, IconButton, confirm, toast } from "@mindattic/electron-react";
import { Sparkline } from "@mindattic/electron-react/rich";
import { useMemo } from "react";
import { host } from "../host";
import { detailActions, type FlowDetailAction } from "./detailActions";
import { errorsInWindow, selectionEdges, selectionSeries, type FlowHistory, type FlowSelection } from "./flowHistory";
import { edgeRate, healthTone, rateText, type FlowHealthSlice, type FlowMetricsSlice, type FlowTopologySlice } from "./flowLayout";

const closeGlyph = "";

const gradeText: Record<string, string> = { good: "Healthy", warn: "Degraded", bad: "Unhealthy", neutral: "Not graded" };

/**
 * The Flow detail drawer (M.ORCH-T3978): the clicked process's or edge's rate over the last 15 minutes as a sparkline
 * (history starts when the Flow tab opens: no slice keeps any), its health and the errors counted, and the existing
 * commands for it (Restart Daemon, Restart session). No command opens a process's log, so it has no log link.
 */
export function FlowDetail({
  selection,
  topology,
  metrics,
  health,
  history,
  onClose,
}: {
  readonly selection: FlowSelection;
  readonly topology: FlowTopologySlice | undefined;
  readonly metrics: FlowMetricsSlice | undefined;
  readonly health: FlowHealthSlice | undefined;
  readonly history: FlowHistory;
  readonly onClose: () => void;
}) {
  const tabs = host.useHostState("tabs");
  const info = host.useHostState("host.info");
  const daemon = host.useHostCall("cmd.daemon.restart");
  const restart = host.useHostCall("cmd.tab.restart");

  const edgeIds = useMemo(() => selectionEdges(selection, topology), [selection, topology]);
  const series = useMemo(() => selectionSeries(history, edgeIds), [history, edgeIds]);
  const actions = useMemo(() => detailActions(selection, topology, tabs, info?.nodeId), [selection, topology, tabs, info?.nodeId]);

  const node = selection.kind === "node" ? topology?.nodes.find((candidate) => candidate.id === selection.id) : undefined;
  const edge = selection.kind === "edge" ? topology?.edges.find((candidate) => candidate.id === selection.id) : undefined;
  const title = node ? node.label || node.id : edge ? `${edge.kind}: ${edge.from} > ${edge.to}` : selection.id;
  const grade = selection.kind === "node" ? health?.nodes?.[selection.id] : health?.edges?.[selection.id];
  const tone = healthTone(grade);
  const reason = grade?.reason ?? "";

  let rate: number | null = null;
  let errors: number | null = null;
  for (const id of edgeIds) {
    const row = metrics?.edges[id];
    if (!row) continue;
    rate = (rate ?? 0) + edgeRate(row);
    errors = (errors ?? 0) + Math.max(0, row.errors);
  }
  const counted = series.rates.some((value) => value !== null);

  const run = async (action: FlowDetailAction) => {
    if (action.kind === "daemon.restart") {
      const ok = await confirm({ title: "Restart Daemon?", message: "Restart this machine's Daemon?", confirmLabel: "Restart" });
      if (!ok) return;
      if ((await daemon.call({})) === false) toast({ kind: "warning", title: "Not restarted", message: "The Daemon couldn't be restarted; the log says why." });
      return;
    }
    const ok = await confirm({
      title: "Restart session?",
      message: `Restart ${action.title}? It ends at its next idle point and resumes the same session on the same login.`,
      confirmLabel: "Restart",
    });
    if (!ok) return;
    if ((await restart.call({ tabId: action.tabId })) === false)
      toast({ kind: "warning", title: "Not restarted", message: `${action.title} couldn't be restarted; the log says why.` });
  };

  return (
    <aside className="orch-flow-detail" aria-label={`Details of ${title}`} data-testid="flow-detail" data-tone={tone}>
      <header className="orch-flow-detail__head">
        <span className="orch-flow-detail__title" title={selection.id}>
          {title}
        </span>
        <IconButton icon={closeGlyph} label="Close the details" onClick={onClose} />
      </header>

      <section className="orch-flow-detail__section">
        <span className="orch-flow-detail__label">Rate, last 15 minutes</span>
        {counted ? (
          <Sparkline values={series.rates} x={series.x} label={`${title} rate`} formatValue={rateText} yMin={0} height={40} />
        ) : (
          <span className="orch-flow-detail__muted">Nothing counted since the Flow tab opened.</span>
        )}
        <span className="orch-flow-detail__muted">
          {rate === null ? "Not counted" : `Now ${rateText(rate)}`} · history starts when the Flow tab opens
        </span>
      </section>

      <section className="orch-flow-detail__section">
        <span className="orch-flow-detail__label">Health</span>
        <span className="orch-flow-detail__grade">{gradeText[tone]}</span>
        {reason.length > 0 && <span className="orch-flow-detail__reason">{reason}</span>}
        {errors !== null && (
          <span className="orch-flow-detail__muted">
            {String(errorsInWindow(series))} errors in this view · {String(errors)} since first counted
          </span>
        )}
      </section>

      {actions.length > 0 && (
        <section className="orch-flow-detail__section orch-flow-detail__actions">
          {actions.map((action) => (
            <Button
              key={action.kind === "tab.restart" ? action.tabId : action.kind}
              busy={action.kind === "daemon.restart" ? daemon.loading : restart.loading}
              onClick={() => void run(action)}
            >
              {action.kind === "daemon.restart" ? "Restart Daemon" : `Restart ${action.title}`}
            </Button>
          ))}
        </section>
      )}
    </aside>
  );
}
