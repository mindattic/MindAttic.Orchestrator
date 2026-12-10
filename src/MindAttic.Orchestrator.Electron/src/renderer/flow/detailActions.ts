import type { TabsSlice } from "./cliRows";
import type { FlowSelection } from "./flowHistory";
import type { FlowTopologySlice } from "./flowLayout";

/**
 * An action the Flow detail drawer offers (M.ORCH-T3978), each an existing command: restart this machine's Daemon
 * (cmd.daemon.restart) or restart a CLI open here (cmd.tab.restart). No command reconnects a mesh link or opens a
 * process's log yet, so the drawer offers neither.
 */
export type FlowDetailAction =
  | { readonly kind: "daemon.restart" }
  | { readonly kind: "tab.restart"; readonly tabId: string; readonly title: string };

/** A CLI's TermHost or CLI node id, p:<nodeId>:term:<session> or p:<nodeId>:cli:<session>, split; undefined for any other id. */
function cliSession(id: string): { readonly node: string; readonly session: string } | undefined {
  const parts = id.split(":");
  if (parts.length !== 4 || parts[0] !== "p" || (parts[2] !== "term" && parts[2] !== "cli")) return undefined;
  const session = parts[3] ?? "";
  return session.length > 0 ? { node: parts[1] ?? "", session } : undefined;
}

/**
 * The actions for a selection: a node, or either end of an edge, that is this machine's Daemon gives Restart Daemon; one
 * that is a CLI on this machine with a terminal tab here gives Restart session. `localNode` is host.info's nodeId.
 */
export function detailActions(
  selection: FlowSelection,
  topology: FlowTopologySlice | undefined,
  tabs: TabsSlice | undefined,
  localNode: string | undefined,
): FlowDetailAction[] {
  if (!localNode) return [];
  const edge = selection.kind === "edge" ? topology?.edges.find((candidate) => candidate.id === selection.id) : undefined;
  const ids = selection.kind === "node" ? [selection.id] : edge ? [edge.from, edge.to] : [];

  const actions: FlowDetailAction[] = [];
  const restarted = new Set<string>();
  for (const id of ids) {
    const node = topology?.nodes.find((candidate) => candidate.id === id);
    if (node?.kind === "daemon" && node.machine === `m:${localNode}` && !actions.some((action) => action.kind === "daemon.restart"))
      actions.push({ kind: "daemon.restart" });

    const cli = cliSession(id);
    if (cli?.node !== localNode || restarted.has(cli.session)) continue;
    for (const login of tabs?.logins ?? []) {
      const tab = login.tabs.find((candidate) => candidate.kind === "terminal" && candidate.id === cli.session);
      if (!tab) continue;
      restarted.add(cli.session);
      actions.push({ kind: "tab.restart", tabId: tab.id, title: tab.title });
      break;
    }
  }
  return actions;
}
