import type { Logger } from "./log.js";
import type { FlowReport, FlowReported } from "./protocol/chat-rpc.js";
import type { ChatFlow } from "./sessions/SessionManager.js";

/** How long ChatHost waits between reports until UiHost's first answer says otherwise. */
export const defaultFlowIntervalMs = 2000;

export interface FlowReporterOptions {
  /** ChatHost's counts now. */
  readonly counts: () => ChatFlow;
  /** Sends a report to UiHost's `flow.report`. */
  readonly report: (report: FlowReport) => Promise<FlowReported>;
  /** Hands on each answer, for what else UiHost says in it (the park time, M.ORCH-T4871). */
  readonly answered?: (answer: FlowReported) => void;
  readonly log: Logger;
  readonly now?: () => Date;
}

function same(a: ChatFlow, b: ChatFlow): boolean {
  return (
    a.chatsOpen === b.chatsOpen &&
    a.turnsRunning === b.turnsRunning &&
    a.heldMessages === b.heldMessages &&
    a.waitingAsks === b.waitingAsks &&
    a.eventsTotal === b.eventsTotal &&
    a.messagesTotal === b.messagesTotal
  );
}

/**
 * Reports ChatHost's flow counts to UiHost when they changed, at most once per interval: the `intervalMs` UiHost's
 * last answer gave, {@link defaultFlowIntervalMs} until it answers. A report that fails is logged once until one
 * goes through, and tried again at the next interval.
 */
export class FlowReporter {
  readonly #options: FlowReporterOptions;
  #intervalMs = defaultFlowIntervalMs;
  #last: ChatFlow | undefined;
  #timer: NodeJS.Timeout | undefined;
  #failing = false;
  #stopped = true;

  constructor(options: FlowReporterOptions) {
    this.#options = options;
  }

  /** The interval between reports now. */
  get intervalMs(): number {
    return this.#intervalMs;
  }

  /** Reports at once when the counts changed, then keeps reporting until `stop`. */
  start(): void {
    if (!this.#stopped) return;
    this.#stopped = false;
    void this.#tick();
  }

  stop(): void {
    this.#stopped = true;
    clearTimeout(this.#timer);
    this.#timer = undefined;
  }

  async #tick(): Promise<void> {
    const counts = this.#options.counts();
    if (this.#last === undefined || !same(this.#last, counts)) {
      const { now = () => new Date() } = this.#options;
      try {
        const answer = await this.#options.report({ ...counts, atUtc: now().toISOString() });
        this.#last = counts;
        this.#failing = false;
        if (Number.isInteger(answer.intervalMs) && answer.intervalMs > 0) this.#intervalMs = answer.intervalMs;
        this.#options.answered?.(answer);
      } catch (err) {
        if (!this.#failing) {
          this.#failing = true;
          this.#options.log.warn("ChatHost's flow could not be reported to UiHost; it keeps trying", { error: err });
        }
      }
    }
    if (this.#stopped) return;
    this.#timer = setTimeout(() => {
      void this.#tick();
    }, this.#intervalMs);
    this.#timer.unref();
  }
}
