import type { StateOf } from "@mindattic/electron-bridge/contract";
import type { TreeNode } from "@mindattic/electron-react";
import type contract from "@mindattic/orchestrator-contract";

/** UiHost's `ticketTree` state: every repo and the children of whatever a login expanded (Core's TicketTreeModel). */
export type TicketTreeSlice = StateOf<typeof contract, "ticketTree">;
export type TicketTreeRepo = TicketTreeSlice["repos"][number];
export type TicketTreeNode = TicketTreeSlice["nodes"][number];

/** What a tree row shows; the tree node's `data`. */
export type TicketRowData = { readonly kind: "repo"; readonly repo: TicketTreeRepo } | { readonly kind: "ticket"; readonly node: TicketTreeNode };

export type TicketNode = TreeNode<TicketRowData>;

export const ticketLevels = ["epic", "feature", "story", "task"] as const;

/** The tree's filters: null (or empty) leaves that filter off. */
export interface TicketFilter {
  readonly repo: string | null;
  readonly status: string | null;
  readonly level: string | null;
  readonly approvedOnly: boolean;
  /** Part of an id or a title. */
  readonly find: string;
}

export const noTicketFilter: TicketFilter = { repo: null, status: null, level: null, approvedOnly: false, find: "" };

/** The expansion this window shows and sends: the global login's (cmd.tickets.expand with no login). */
export const GLOBAL_LOGIN = "";

export const ticketKeys = {
  repo: (repo: string) => `r|${repo}`,
  ticket: (id: string) => `t|${id}`,
};

/** The repo name or ticket id a node key stands for, as cmd.tickets.expand takes it. */
export function idOfKey(key: string): string {
  return key.slice(2);
}

/** Whether `node` passes the filters by itself (the repo filter applies to its repo row). */
export function matchesFilter(node: TicketTreeNode, filter: TicketFilter): boolean {
  if (filter.status && node.status !== filter.status) return false;
  if (filter.level && node.level !== filter.level) return false;
  if (filter.approvedOnly && node.approval !== "approved") return false;
  const find = filter.find.trim().toLowerCase();
  return !find || node.id.toLowerCase().includes(find) || node.title.toLowerCase().includes(find);
}

const filtering = (filter: TicketFilter) => filter.status !== null || filter.level !== null || filter.approvedOnly || filter.find.trim() !== "";

/**
 * The tree's nodes: each repo (a group), its roots and, under each expandable ticket, its loaded children in the slice's
 * tree order (an expandable ticket not yet loaded is an empty group, so its chevron shows). With a filter on, a ticket
 * shows when it or a loaded descendant passes; a repo shows unless the repo filter leaves it out.
 */
export function ticketNodes(slice: TicketTreeSlice | undefined, filter: TicketFilter = noTicketFilter): TicketNode[] {
  if (!slice) return [];
  const children = new Map<string, TicketTreeNode[]>();
  for (const node of slice.nodes) {
    const parent = node.parentId === null ? ticketKeys.repo(node.repo) : ticketKeys.ticket(node.parentId);
    const list = children.get(parent);
    if (list) list.push(node);
    else children.set(parent, [node]);
  }
  const on = filtering(filter);

  const build = (node: TicketTreeNode): TicketNode | undefined => {
    const kids = (children.get(ticketKeys.ticket(node.id)) ?? []).flatMap((kid) => build(kid) ?? []);
    if (on && kids.length === 0 && !matchesFilter(node, filter)) return undefined;
    const group = node.expandable || node.childCount > 0;
    return { key: ticketKeys.ticket(node.id), label: `${node.id} ${node.title}`, data: { kind: "ticket", node }, ...(group ? { children: kids } : {}) };
  };

  return slice.repos
    .filter((repo) => !filter.repo || repo.repo === filter.repo)
    .map((repo) => ({
      key: ticketKeys.repo(repo.repo),
      label: repo.repo,
      data: { kind: "repo", repo },
      children: (children.get(ticketKeys.repo(repo.repo)) ?? []).flatMap((root) => build(root) ?? []),
    }));
}

/** The node keys of what the global login has expanded. */
export function expandedKeysOf(slice: TicketTreeSlice | undefined): Set<string> {
  if (!slice) return new Set();
  const repos = new Map(slice.repos.map((repo) => [repo.repo.toLowerCase(), repo.repo]));
  const tickets = new Map(slice.nodes.map((node) => [node.id.toLowerCase(), node.id]));
  return new Set(
    (slice.expanded[GLOBAL_LOGIN] ?? []).map((id) => {
      const repo = repos.get(id.toLowerCase());
      return repo !== undefined ? ticketKeys.repo(repo) : ticketKeys.ticket(tickets.get(id.toLowerCase()) ?? id);
    }),
  );
}

/** The cmd.tickets.expand and cmd.tickets.collapse calls that take the tree from `slice`'s expansion to `keys`. */
export function expansionChanges(slice: TicketTreeSlice | undefined, keys: ReadonlySet<string>): { expand: string[]; collapse: string[] } {
  const now = expandedKeysOf(slice);
  return {
    expand: [...keys].filter((key) => !now.has(key)).map(idOfKey),
    collapse: [...now].filter((key) => !keys.has(key)).map(idOfKey),
  };
}

/**
 * What to expand to reveal ticket `id`: its repo, then its ancestors from the top, or undefined when the ticket isn't in
 * the slice (nothing loaded names it yet).
 */
export function revealPath(slice: TicketTreeSlice | undefined, id: string): string[] | undefined {
  if (!slice) return undefined;
  const byId = new Map(slice.nodes.map((node) => [node.id.toUpperCase(), node]));
  const node = byId.get(id.toUpperCase());
  if (!node) return undefined;
  const path: string[] = [];
  for (let parent = node.parentId; parent !== null; parent = byId.get(parent.toUpperCase())?.parentId ?? null) path.unshift(parent);
  return [node.repo, ...path];
}

/** What tickets/{id} says while the tree doesn't show `id`, by what cmd.tickets.reveal answered (`found`, by upper-case id: its
 * repo, or null for no such ticket; absent while it's asked). */
export function revealNote(id: string, found: ReadonlyMap<string, string | null>): string {
  const repo = found.get(id.toUpperCase());
  if (repo === undefined) return `Finding ${id} in the tree…`;
  if (repo === null) return `There's no ticket ${id}.`;
  return `${id} is in ${repo}, under a finished branch the tree leaves out.`;
}

/** The key of ticket `id` as the slice spells it, when it is there. */
export function ticketKeyOf(slice: TicketTreeSlice | undefined, id: string): string | undefined {
  const node = slice?.nodes.find((n) => n.id.toUpperCase() === id.toUpperCase());
  return node ? ticketKeys.ticket(node.id) : undefined;
}

export type LeafState = "working" | "blocked" | "ready";

/** A leaf's state: being worked, blocked by an open prerequisite, or ready (open and approved); none otherwise. */
export function leafStateOf(node: TicketTreeNode): LeafState | undefined {
  if (node.working) return "working";
  if (node.status !== "open") return undefined;
  if (node.blocked) return "blocked";
  return node.approval === "approved" ? "ready" : undefined;
}

/** Whether a row is a container (it shows a progress bar). */
export const isContainer = (node: TicketTreeNode): boolean => node.expandable || node.childCount > 0;

/** The statuses the loaded tickets have, sorted, for the status filter. */
export function statusesOf(slice: TicketTreeSlice | undefined): string[] {
  return [...new Set((slice?.nodes ?? []).map((node) => node.status))].sort();
}
