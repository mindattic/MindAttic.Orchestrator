/** Renderer tasks longer than this, in milliseconds, are logged (M.ORCH-T4694). */
export const LONG_TASK_MS = 50;

/** The log line for one long task. */
export function longTaskLine(entry: Pick<PerformanceEntry, "duration" | "startTime" | "name">): string {
  return `Long renderer task: ${String(Math.round(entry.duration))} ms at ${String(Math.round(entry.startTime))} ms (${entry.name})`;
}

/**
 * Logs every renderer task over `thresholdMs` as a console warning, which Main's renderer console forwarding writes to the
 * app's log under `renderer`. Dev builds only: main.tsx loads it behind import.meta.env.DEV. Returns the stop.
 */
export function logLongTasks(thresholdMs: number = LONG_TASK_MS): () => void {
  if (typeof PerformanceObserver === "undefined" || !PerformanceObserver.supportedEntryTypes.includes("longtask"))
    return () => undefined;
  const observer = new PerformanceObserver((list) => {
    for (const entry of list.getEntries()) if (entry.duration > thresholdMs) console.warn(longTaskLine(entry));
  });
  observer.observe({ type: "longtask", buffered: true });
  return () => {
    observer.disconnect();
  };
}
