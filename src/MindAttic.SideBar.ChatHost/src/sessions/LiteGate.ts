import os from "node:os";

/** The settings for how many CliLite turns may run at once: the free RAM kept back, and what one working session takes. */
export const cliLiteReserveMbEnvVar = "MINDATTIC_CLILITE_RESERVE_MB";
export const cliLiteSessionMbEnvVar = "MINDATTIC_CLILITE_SESSION_MB";
/** How often waiting turns recheck free RAM, in ms. */
export const cliLiteRecheckMsEnvVar = "MINDATTIC_CLILITE_RECHECK_MS";
/**
 * How long a CliLite chat sits idle after a turn before it parks, in seconds (M.ORCH-T5503): parking ends its claude.exe
 * (about 200 MB) and its next message resumes the session, so an open CliLite costs memory only while it works. 0 turns it
 * off, leaving UiHost's ParkIdleCliMinutes as for any chat.
 */
export const cliLiteParkSecondsEnvVar = "MINDATTIC_CLILITE_PARK_SECONDS";
const defaultParkSeconds = 10;
const defaultReserveMb = 2048;
const defaultSessionMb = 450;
const defaultRecheckMs = 2_000;
const mb = 1024 * 1024;

function positiveInt(value: string | undefined, fallback: number): number {
  const parsed = Number.parseInt(value ?? "", 10);
  return Number.isFinite(parsed) && parsed > 0 ? parsed : fallback;
}

/** The idle time after a turn that parks a CliLite chat, in ms, from {@link cliLiteParkSecondsEnvVar}; 0 when it is off. */
export function cliLiteParkMs(env: NodeJS.ProcessEnv = process.env): number {
  const parsed = Number.parseInt(env[cliLiteParkSecondsEnvVar] ?? "", 10);
  const seconds = Number.isFinite(parsed) && parsed >= 0 ? parsed : defaultParkSeconds;
  return seconds * 1000;
}

interface Waiter {
  readonly resolve: () => void;
}

/**
 * Caps the CliLite turns running at once from free physical RAM (M.ORCH-T5494): a turn may start while fewer run than
 * max(1, floor((free MB - reserve) / per session)). The rest wait, oldest first, and are let in as turns end and on a
 * short timer. Running turns are counted against RAM that already excludes theirs, on purpose: a claude.exe takes seconds to
 * grow, so a burst of messages must not all be let in before their memory shows.
 */
export class LiteGate {
  readonly #env: NodeJS.ProcessEnv;
  readonly #freeMem: () => number;
  readonly #waiting: Waiter[] = [];
  #working = 0;
  #timer: NodeJS.Timeout | undefined;

  constructor(env: NodeJS.ProcessEnv = process.env, freeMem: () => number = os.freemem) {
    this.#env = env;
    this.#freeMem = freeMem;
  }

  /** The free RAM in MB, and how many turns may run with it. */
  get room(): { freeMb: number; allowed: number } {
    const reserve = positiveInt(this.#env[cliLiteReserveMbEnvVar], defaultReserveMb);
    const perSession = positiveInt(this.#env[cliLiteSessionMbEnvVar], defaultSessionMb);
    const freeMb = Math.floor(this.#freeMem() / mb);
    return { freeMb, allowed: Math.max(1, Math.floor((freeMb - reserve) / perSession)) };
  }

  /** Takes a slot now when there is room; else undefined. */
  tryAcquire(): boolean {
    if (this.#waiting.length > 0 || this.#working >= this.room.allowed) return false;
    this.#working++;
    return true;
  }

  /** Waits for a slot; aborting gives up the place in line, and the promise rejects. */
  acquire(signal: AbortSignal): Promise<void> {
    if (this.tryAcquire()) return Promise.resolve();
    return new Promise<void>((resolve, reject) => {
      const waiter: Waiter = {
        resolve: () => {
          signal.removeEventListener("abort", aborted);
          resolve();
        },
      };
      const aborted = (): void => {
        const at = this.#waiting.indexOf(waiter);
        if (at >= 0) this.#waiting.splice(at, 1);
        this.#schedule();
        reject(new Error("The wait for memory was given up."));
      };
      if (signal.aborted) {
        reject(new Error("The wait for memory was given up."));
        return;
      }
      signal.addEventListener("abort", aborted, { once: true });
      this.#waiting.push(waiter);
      this.#schedule();
    });
  }

  /** Gives back a slot taken by {@link acquire} or {@link tryAcquire}. */
  release(): void {
    if (this.#working > 0) this.#working--;
    this.#admit();
  }

  #admit(): void {
    while (this.#waiting.length > 0 && this.#working < this.room.allowed) {
      this.#working++;
      this.#waiting.shift()?.resolve();
    }
    this.#schedule();
  }

  #schedule(): void {
    if (this.#waiting.length === 0) {
      clearInterval(this.#timer);
      this.#timer = undefined;
    } else if (this.#timer === undefined) {
      this.#timer = setInterval(() => {
        this.#admit();
      }, positiveInt(this.#env[cliLiteRecheckMsEnvVar], defaultRecheckMs));
      this.#timer.unref();
    }
  }
}
