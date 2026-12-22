// Everything the page polls (M.ORCH-T5539): one interval (the SideBarPollSeconds setting) and always when the page is idle, so a
// refresh never goes ahead of input or drawing. The host's own polls are Core's BackgroundPoll.

let pollMs = 20_000;

/** Sets the poll interval (the preferences slice's pollSeconds); a poll already waiting takes it after its next pass. */
export function setPollSeconds(seconds: number): void {
  if (Number.isFinite(seconds) && seconds > 0) pollMs = seconds * 1000;
}

/**
 * Runs `pass` once per poll interval, in an idle moment, until the returned function is called. The next wait starts when the
 * pass ends, so a slow one is never overlapped. A page that stays busy gets its pass one interval late at the most. `atMostMs`
 * caps the interval for a report that lapses on its reader without it.
 */
export function everyPoll(pass: () => unknown, atMostMs = Number.POSITIVE_INFINITY): () => void {
  let stopped = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let idle: number | undefined;
  const wait = () => Math.min(pollMs, atMostMs);
  const run = async () => {
    try {
      await pass();
    } catch {
      // The next pass tries again.
    }
    if (!stopped) arm();
  };
  const arm = () => {
    timer = setTimeout(() => {
      idle = requestIdleCallback(() => void run(), { timeout: wait() });
    }, wait());
  };
  arm();
  return () => {
    stopped = true;
    clearTimeout(timer);
    if (idle !== undefined) cancelIdleCallback(idle);
  };
}
