import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import type { OrchestratorRoute } from "../../shared/deeplink";
import type { FlowMetricsSlice, FlowTopologySlice } from "./flowLayout";

export type TabsSlice = StateOf<typeof contract, "tabs">;
export type AssignedSlice = StateOf<typeof contract, "assigned">;

/**
 * One open CLI in the Flow tab's table (M.ORCH-T3981). A null field is one no slice carries for it: the table shows it
 * as a dash. No slice carries a CLI's context percent or its count of viewers yet, so those are always null.
 */
export interface CliRow {
  readonly tabId: string;
  readonly tab: string;
  readonly login: string | null;
  readonly node: string | null;
  readonly state: string | null;
  readonly contextPercent: number | null;
  readonly ticket: string | null;
  readonly pipe: string | null;
  readonly viewers: number | null;
  readonly bytesPerSecond: number | null;
  readonly lastOutput: string | null;
}

/** A TermHost node's id, p:<nodeId>:term:<sessionId>, split; undefined for any other node id. */
function termHost(id: string): { readonly machine: string; readonly session: string } | undefined {
  const parts = id.split(":");
  if (parts.length !== 4 || parts[0] !== "p" || parts[2] !== "term") return undefined;
  return { machine: `m:${parts[1] ?? ""}`, session: parts[3] ?? "" };
}

/**
 * Every open CLI on every node: each login's terminal tabs, then each TermHost the topology has that no tab shows. The
 * node is the machine the topology puts its TermHost on, else the tab's own; the pipe is that TermHost's Flow node; the
 * rate and last output are its `cli` edge's (both ways together), the ticket the active one worked by its session.
 */
export function cliRows(
  tabs: TabsSlice | undefined,
  topology: FlowTopologySlice | undefined,
  metrics: FlowMetricsSlice | undefined,
  assigned: AssignedSlice | undefined,
): CliRow[] {
  const labels = new Map<string, string>();
  const hosts = new Map<string, { readonly id: string; readonly machine: string }>();
  for (const node of topology?.nodes ?? []) {
    if (node.kind === "machine") labels.set(node.id, node.label);
    const host = node.kind === "termhost" ? termHost(node.id) : undefined;
    if (host && host.session.length > 0) hosts.set(host.session, { id: node.id, machine: host.machine });
  }

  const cliEdges = new Map<string, string>();
  for (const edge of topology?.edges ?? []) {
    if (edge.kind !== "cli") continue;
    const host = termHost(edge.from);
    if (host) cliEdges.set(host.session, edge.id);
  }

  const tickets = new Map<string, string>();
  for (const login of assigned?.logins ?? []) {
    for (const ticket of login.active) {
      if (ticket.sessionId && !tickets.has(ticket.sessionId)) tickets.set(ticket.sessionId, ticket.id);
    }
  }

  const row = (tabId: string, tab: string, login: string | null, tabNode: string | null, state: string | null): CliRow => {
    const host = hosts.get(tabId);
    const edgeId = cliEdges.get(tabId);
    const flow = edgeId === undefined ? undefined : metrics?.edges[edgeId];
    return {
      tabId,
      tab,
      login,
      node: (host && labels.get(host.machine)) ?? tabNode ?? host?.machine.slice(2) ?? null,
      state,
      contextPercent: null,
      ticket: tickets.get(tabId) ?? null,
      pipe: host?.id ?? null,
      viewers: null,
      bytesPerSecond: flow ? flow.bytesSentPerSecond + flow.bytesReceivedPerSecond : null,
      lastOutput: flow?.lastActivity ?? null,
    };
  };

  const rows: CliRow[] = [];
  const seen = new Set<string>();
  for (const login of tabs?.logins ?? []) {
    for (const tab of login.tabs) {
      if (tab.kind !== "terminal" || seen.has(tab.id)) continue;
      seen.add(tab.id);
      rows.push(row(tab.id, tab.title, login.login, tab.node, tab.status));
    }
  }
  for (const session of hosts.keys()) {
    if (seen.has(session)) continue;
    seen.add(session);
    rows.push(row(session, session, null, null, null));
  }
  return rows;
}

/** Where a row's click goes: the CLI in the Code tab, code/cli/{tabId}. */
export function cliRowRoute(row: CliRow): OrchestratorRoute {
  return { kind: "cli", tabId: row.tabId };
}

/** A byte rate as text: B/s, KB/s or MB/s. */
export function formatRate(bytesPerSecond: number): string {
  if (bytesPerSecond < 1024) return `${String(Math.round(bytesPerSecond))} B/s`;
  if (bytesPerSecond < 1024 * 1024) return `${(bytesPerSecond / 1024).toFixed(1)} KB/s`;
  return `${(bytesPerSecond / (1024 * 1024)).toFixed(1)} MB/s`;
}
