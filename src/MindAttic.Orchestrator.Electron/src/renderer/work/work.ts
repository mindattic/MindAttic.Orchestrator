import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

export type AssignedSlice = StateOf<typeof contract, "assigned">;
export type LoginAssigned = AssignedSlice["logins"][number];
export type WorkTicket = LoginAssigned["assigned"][number];
export type PersonEntry = AssignedSlice["people"][number];
export type AgentsSlice = StateOf<typeof contract, "agents">;
export type LoginAgents = AgentsSlice["logins"][number];
export type AgentEntry = LoginAgents["agents"][number];
export type ReposSlice = StateOf<typeof contract, "repos">;
export type RepoTileEntry = ReposSlice["repos"][number];
export type QueueRowEntry = ReposSlice["queue"][number];

/** A login's work lists as WPF's Assigned work tabs name them, in its order. */
export const workLists = [
  { key: "assigned", label: "Assigned" },
  { key: "unassigned", label: "Unassigned" },
  { key: "active", label: "Active" },
  { key: "pending", label: "Pending" },
  { key: "closed", label: "Closed" },
  { key: "wontDo", label: "Won't do" },
] as const satisfies readonly { key: keyof LoginAssigned; label: string }[];

export type WorkListKey = (typeof workLists)[number]["key"];

/** "Assigned (3)": a list's tab label with its count. */
export const listLabel = (label: string, count: number): string => `${label} (${count.toLocaleString()})`;

/** The login's work in the slice (any case); undefined when the slice has none for it. */
export const workOf = (slice: AssignedSlice | undefined, login: string | undefined): LoginAssigned | undefined =>
  login === undefined ? undefined : slice?.logins.find((entry) => entry.login.toLowerCase() === login.toLowerCase());

/** The login the panel shows: `wanted` while the slice has it, else the first with work. */
export function shownLogin(slice: AssignedSlice | undefined, wanted: string | undefined): string | undefined {
  return workOf(slice, wanted)?.login ?? slice?.logins[0]?.login;
}

/** A ticket row's one line, as WPF's queue row: "+2 · feature · Summary", the priority only when it isn't 0. */
export const ticketLine = (ticket: WorkTicket): string => [ticket.priority, ticket.type, ticket.name ?? ticket.summary].filter(Boolean).join(" · ");

/** A ticket row's note: who works it, what it waits on, its status. */
export const ticketNote = (ticket: WorkTicket): string => [ticket.assignee, ticket.waiting, ticket.status].filter(Boolean).join(" · ");

/** A person's room as a badge kind: room to work is good, out of room warns, not signed in is plain. */
export function roomKind(room: PersonEntry["room"]): "good" | "warn" | "neutral" {
  return room === "hasRoom" ? "good" : room === "outOfRoom" ? "warn" : "neutral";
}

/** The agents count over every login: "3 agents, 1 running". */
export function agentsSummary(slice: AgentsSlice | undefined): string {
  const all = slice?.logins.flatMap((entry) => entry.agents) ?? [];
  const running = all.filter((agent) => agent.isRunning).length;
  return `${all.length.toLocaleString()} agent${all.length === 1 ? "" : "s"}, ${running.toLocaleString()} running`;
}

/** A repo tile's tone by its state, as WPF's tile colour: working is good, waiting on you warns, dormant with tickets is accent. */
export function repoTone(tile: Pick<RepoTileEntry, "state" | "openTickets">): "good" | "warn" | "accent" | "neutral" {
  if (tile.state === "working") return "good";
  if (tile.state === "waiting") return "warn";
  return tile.openTickets > 0 ? "accent" : "neutral";
}

/** "3 open": a tile's open tickets, empty at none. */
export const openText = (count: number): string => (count > 0 ? `${count.toLocaleString()} open` : "");

/** Repos whose name or headline holds `search` (any case); every repo for a blank search. */
export function filterRepos(repos: readonly RepoTileEntry[], search: string): RepoTileEntry[] {
  const term = search.trim().toLowerCase();
  return term === "" ? [...repos] : repos.filter((repo) => repo.name.toLowerCase().includes(term) || repo.headline.toLowerCase().includes(term));
}

/** The queue in rank order, the scheduler's next first among equals. */
export const queueInOrder = (queue: readonly QueueRowEntry[]): QueueRowEntry[] =>
  [...queue].sort((a, b) => a.rank - b.rank || Number(b.isNext) - Number(a.isNext));
