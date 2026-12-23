import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import { ticketChipText } from "./cliActivity";
import { waitLabel } from "./waitClock";

// What the sidebar says of the Foreman (M.ORCH-T5556): its strip's line, and why a CLI is idle, in a few words on its row. Pure.

export type ForemanSlice = StateOf<typeof contract, "foreman">;
export type ForemanCliRow = ForemanSlice["clis"][number];

/** The ForemanMode setting's values, as the switch shows them. */
export const FOREMAN_MODES = [
  { value: "off", label: "Off", tip: "The Foreman does nothing" },
  { value: "watch", label: "Watch", tip: "Shows what each idle CLI would be given, and types nothing" },
  { value: "on", label: "On", tip: "Gives idle CLIs their next ticket" },
] as const;

/** A row's reason in a few words, by the engine's name for it; one not here shows the engine's own words. */
const SHORT: Readonly<Record<string, string>> = {
  Asking: "waiting on you",
  Goal: "on a goal",
  WindowStop: "usage limit reached",
  MovingLogin: "moving to another login",
  Moving: "moving to another login",
  OwnWake: "wakes itself soon",
  AllocateOff: "/allocate is off",
  Menu: "Launcher menu",
  NotClaude: "no Claude in it",
  Unreadable: "can't be read",
  NoApprovedWork: "no approved work",
  Blocked: "work is blocked",
  BeingWorked: "work is taken",
  Elsewhere: "work is for others",
  Released: "gave its work back",
  Skipped: "repo is skipped",
  Pace: "held: pace",
  Ram: "held: RAM",
  Disk: "held: disk",
  QuietHours: "held: quiet hours",
  Paused: "paused in settings",
  Unknown: "work unknown",
  StalePlan: "waiting for the daemon",
  Typed: "just prompted",
  CoolDown: "prompted lately",
  BackOff: "took no work last time",
  StartRate: "starts soon",
  AllocateMark: "/allocate won't turn on",
};

/** What the strip says under its switch. */
export function foremanLine(slice: ForemanSlice): string {
  if (slice.daemonRunning === false) return "The daemon isn't running";
  if (slice.mode === "off") return "Off: idle CLIs are left as they are";
  if (!slice.looked) return "Waiting for its first look";
  return [
    `${String(slice.working)} working`,
    `${String(slice.idle)} idle`,
    ...(slice.leftAlone > 0 ? [`${String(slice.leftAlone)} left alone`] : []),
    ...(slice.overLimit > 0 ? [`${String(slice.overLimit)} idle too long`] : []),
  ].join(", ");
}

/** What a CLI's row says: how long it has been idle and why, or the ticket it is next for; undefined while it works. */
export function idleNote(cli: ForemanCliRow, now: number): { readonly text: string; readonly tip: string } | undefined {
  if (cli.state === "working") return undefined;
  const next = cli.nextTicket;
  const why = cli.reason ? (SHORT[cli.reason] ?? cli.why ?? cli.reason) : next ? `next: ${ticketChipText(next)}` : cli.why;
  const since = cli.idleSince ? Date.parse(cli.idleSince) : Number.NaN;
  const ms = now - since;
  const idle = Number.isNaN(since) ? "" : ms < 60_000 ? "idle" : `idle ${waitLabel(ms)}`;
  const text = [idle, why].filter(Boolean).join(": ");
  if (text === "") return undefined;
  const tip = [
    `Foreman: ${text}`,
    ...(cli.why && cli.why !== why ? [cli.why] : []),
    ...(next ? [`Next ticket: ${next}`] : []),
    ...(cli.overLimit ? ["Idle longer than the limit"] : []),
  ].join("\n");
  return { text, tip };
}
