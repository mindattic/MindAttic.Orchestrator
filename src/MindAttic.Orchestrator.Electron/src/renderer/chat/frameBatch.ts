/** Collects values and hands them to `flush` together, once per scheduled frame (M.ORCH-T4695). */
export interface FrameBatch<T> {
  add(value: T): void;
  /** Drops what is waiting and the frame it waits for. */
  cancel(): void;
}

/** Schedules a callback for the next frame; returns a handle `cancelFrame` takes. */
export type ScheduleFrame = (callback: () => void) => number;

/**
 * Batches values per animation frame: however many arrive before the frame, `flush` runs once with all of them in order.
 * `schedule` and `cancelFrame` default to requestAnimationFrame and cancelAnimationFrame.
 */
export function createFrameBatch<T>(
  flush: (values: T[]) => void,
  schedule: ScheduleFrame = (callback) => requestAnimationFrame(callback),
  cancelFrame: (handle: number) => void = (handle) => {
    cancelAnimationFrame(handle);
  },
): FrameBatch<T> {
  let pending: T[] = [];
  let frame: number | null = null;
  return {
    add(value) {
      pending.push(value);
      if (frame !== null) return;
      frame = schedule(() => {
        frame = null;
        const values = pending;
        pending = [];
        if (values.length > 0) flush(values);
      });
    },
    cancel() {
      if (frame !== null) cancelFrame(frame);
      frame = null;
      pending = [];
    },
  };
}
