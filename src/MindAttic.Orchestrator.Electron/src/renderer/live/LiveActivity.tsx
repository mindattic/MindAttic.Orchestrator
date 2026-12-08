import { Card, EmptyState, IconButton } from "@mindattic/electron-react";
import { useEffect, useState } from "react";
import { openRoute } from "../app/routes";
import { host } from "../host";
import { isOverdue, overdueText, span, type LiveActivityRow } from "./live";

const playGlyph = "";

/** One running session with no ticket: its repo, what it's doing, how long it has run, the overdue flag and a jump to its CLI. */
export function LiveActivityCard({ row, nowMs }: { readonly row: LiveActivityRow; readonly nowMs: number }) {
  const overdue = isOverdue(row, nowMs);
  return (
    <Card
      data-testid="live-activity-row"
      aria-label={`${row.repo}: ${row.summary}. No ticket attributed yet`}
      title={row.repo}
      subtitle={span(nowMs - Date.parse(row.startedUtc))}
      actions={
        <IconButton icon={playGlyph} label={`Jump to the CLI on ${row.repo}`} onClick={() => { openRoute({ kind: "cli", tabId: row.sessionId }); }} />
      }
    >
      <div className="orch-live__summary">{row.summary}</div>
      {overdue && <div className="orch-live__overdue">{overdueText(row, nowMs)}</div>}
    </Card>
  );
}

/** The activity slice's rows as cards, or an empty line. */
export function LiveActivityList({ rows, nowMs }: { readonly rows: readonly LiveActivityRow[]; readonly nowMs: number }) {
  if (rows.length === 0) return <p className="orch-live__empty">Every running session has a ticket.</p>;
  return (
    <div className="orch-live" data-testid="live-activity">
      {rows.map((row) => (
        <LiveActivityCard key={row.sessionId} row={row} nowMs={nowMs} />
      ))}
    </div>
  );
}

/** The time now, read again every 30 seconds so the run lengths and the overdue flag move on. */
export function useNow(everyMs = 30_000): number {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = setInterval(() => { setNow(Date.now()); }, everyMs);
    return () => { clearInterval(timer); };
  }, [everyMs]);
  return now;
}

/** panel/activity: every running session with no ticket attributed (the activity slice), as WPF's Live activity cards. */
export function LiveActivity() {
  const activity = host.useHostState("activity");
  const now = useNow();
  return activity ? (
    <div className="orch-live-panel">
      <LiveActivityList rows={activity.rows} nowMs={now} />
    </div>
  ) : (
    <EmptyState title="Live activity" description="Connecting to the backend..." />
  );
}
