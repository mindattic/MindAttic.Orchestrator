import type { BadgeKind } from "@mindattic/electron-react";
import { countdown } from "../sidebar/loginCards";
import type { UnattendedLogin } from "../pacing/pacing";
import type { NodeHostStats } from "../live/live";

/** A login's unattended state as its badge reads it. */
export function stateBadge(state: UnattendedLogin["state"]): { readonly label: string; readonly kind: BadgeKind } {
  switch (state) {
    case "working":
      return { label: "working", kind: "busy" };
    case "idle":
      return { label: "idle", kind: "idle" };
    case "waitingReset":
      return { label: "waiting for reset", kind: "warn" };
    case "weeklyCutoff":
      return { label: "weekly cutoff", kind: "warn" };
    case "memoryHold":
      return { label: "memory hold", kind: "bad" };
    case "locked":
      return { label: "locked", kind: "neutral" };
    case "off":
      return { label: "off", kind: "neutral" };
  }
}

/** "Resumes in 3hr 14m (14:05)", counted down from the login's until on this machine's clock; empty when nothing times it. */
export function resumeText(until: string | null, nowMs: number): string {
  const left = countdown(until, nowMs);
  if (left === undefined || until === null) return "";
  return `Resumes in ${left} (${new Date(until).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })})`;
}

/** A node's admission as its badge reads it, or that it sent none. */
export function admissionBadge(level: NodeHostStats["admissionLevel"]): {
  readonly label: string;
  readonly kind: BadgeKind;
} {
  if (level === null) return { label: "no reading", kind: "neutral" };
  return { label: level, kind: level === "ok" ? "good" : level === "tight" ? "warn" : "bad" };
}
