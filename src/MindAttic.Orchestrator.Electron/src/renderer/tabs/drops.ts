import type { DropPosition } from "@mindattic/electron-react";
import {
  rowOfKey,
  type SidebarLogin,
  type SidebarMachine,
  type SidebarNode,
  type SidebarRow,
} from "../sidebar/sidebarNodes";
import type { TabEntry } from "./tabStrip";

/** Why a tab drag doesn't reorder the strip yet: no contract command reorders tabs (M.ORCH-T4079). */
export const TAB_REORDER_TIP = "Reordering tabs waits on Core (M.ORCH-T4079)";
/** Why a tab dropped on another machine's login doesn't move: cmd.tab.move takes no machine yet (M.ORCH-T4080). */
export const TAB_MOVE_NODE_TIP = "Moving a CLI to another machine waits on Core (M.ORCH-T4080)";
/** Why a login drag doesn't reorder the sidebar yet: no contract command writes the shared login order (M.ORCH-T4081). */
export const LOGIN_REORDER_TIP = "Reordering logins waits on Core (M.ORCH-T4081)";

/** What a drop does, on the rules of WPF's MaTabControl reorder, LoginDragDrop and LoginReorderDrag. */
export type DropPlan =
  | { readonly kind: "moveTab"; readonly params: { readonly tabId: string; readonly toLogin: string } }
  | {
      readonly kind: "moveTabToNode";
      readonly params: { readonly tabId: string; readonly toLogin: string; readonly toNode: string };
    }
  | {
      readonly kind: "reorderTab";
      readonly params: { readonly tabId: string; readonly before?: string; readonly after?: string };
    }
  | {
      readonly kind: "reorderLogin";
      readonly params: {
        readonly nodeId: string;
        readonly login: string;
        readonly before?: string;
        readonly after?: string;
      };
    }
  | { readonly kind: "rejected" };

const REJECTED: DropPlan = { kind: "rejected" };

/** The command a plan waits on, or undefined when it runs now (only a move to another login on this machine does). */
export function waitingOn(plan: DropPlan): string | undefined {
  switch (plan.kind) {
    case "reorderTab":
      return TAB_REORDER_TIP;
    case "moveTabToNode":
      return TAB_MOVE_NODE_TIP;
    case "reorderLogin":
      return LOGIN_REORDER_TIP;
    default:
      return undefined;
  }
}

/** The neighbours a key lands between in `keys` (the new order): the one after it and the one before it. */
function neighbours(keys: readonly string[], moved: string): { before?: string; after?: string } {
  const index = keys.indexOf(moved);
  const after = index > 0 ? keys[index - 1] : undefined;
  const before = index >= 0 && index < keys.length - 1 ? keys[index + 1] : undefined;
  return { ...(before === undefined ? {} : { before }), ...(after === undefined ? {} : { after }) };
}

/** The tab strip's reorder (every key in the new order and the moved one) as a reorder between its new neighbours. */
export function tabReorderPlan(keys: readonly string[], moved: string): DropPlan {
  if (!keys.includes(moved) || keys.length < 2) return REJECTED;
  return { kind: "reorderTab", params: { tabId: moved, ...neighbours(keys, moved) } };
}

/** A login a drop can land on: the login row itself, or one of its CLI and leaf rows. */
export interface DropLogin {
  readonly machine: SidebarMachine;
  readonly login: SidebarLogin;
}

/** The login under a sidebar row, or undefined for a machine, the Agents node or an agent. */
export function loginOfRow(row: SidebarRow | undefined): DropLogin | undefined {
  switch (row?.kind) {
    case "login":
    case "cli":
    case "generalPrompt":
    case "add":
      return { machine: row.machine, login: row.login };
    default:
      return undefined;
  }
}

const sameEmail = (a: string, b: string): boolean => a.toLowerCase() === b.toLowerCase();

/**
 * Tab `tabId` (on this machine's login `fromLogin`) dropped on login `to`: another login here moves the CLI, another machine's
 * login moves it there; its own login, or a locked login (which opens no CLI), takes nothing.
 */
export function tabDropPlan(tabId: string, fromLogin: string, to: DropLogin | undefined): DropPlan {
  if (!to || to.login.locked) return REJECTED;
  if (!to.machine.isThis)
    return { kind: "moveTabToNode", params: { tabId, toLogin: to.login.email, toNode: to.machine.nodeId } };
  if (sameEmail(to.login.email, fromLogin)) return REJECTED;
  return { kind: "moveTab", params: { tabId, toLogin: to.login.email } };
}

/**
 * A drop in the sidebar tree: a CLI of this machine onto another login (its row or any row under it) moves it, onto a CLI of its
 * own login reorders it; a login onto another login of the same machine reorders the logins, never leaving its machine's group
 * (a drop into a login row lands before it). One dragged row at a time; anything else is rejected.
 */
export function treeDropPlan(
  nodes: readonly SidebarNode[],
  drop: { readonly keys: readonly string[]; readonly target: string; readonly position: DropPosition },
): DropPlan {
  const [key] = drop.keys;
  if (drop.keys.length !== 1 || key === undefined || key === drop.target) return REJECTED;
  const source = rowOfKey(nodes, key);
  const target = rowOfKey(nodes, drop.target);
  if (source?.kind === "cli") {
    if (!source.machine.isThis) return REJECTED;
    if (target?.kind === "cli" && target.machine.isThis && sameEmail(target.login.email, source.login.email)) {
      const placed = drop.position === "after" ? { after: target.cli.tabId } : { before: target.cli.tabId };
      return { kind: "reorderTab", params: { tabId: source.cli.tabId, ...placed } };
    }
    return tabDropPlan(source.cli.tabId, source.login.email, loginOfRow(target));
  }
  if (source?.kind === "login") {
    if (target?.kind !== "login" || target.machine.nodeId !== source.machine.nodeId) return REJECTED;
    if (sameEmail(target.login.email, source.login.email)) return REJECTED;
    const placed = drop.position === "after" ? { after: target.login.email } : { before: target.login.email };
    return { kind: "reorderLogin", params: { nodeId: source.machine.nodeId, login: source.login.email, ...placed } };
  }
  return REJECTED;
}

/** The drag ghost's text for a moving tab: its name, repo and login. */
export function ghostText(tab: TabEntry, login: string): string {
  return [tab.title, tab.repo, login].filter(Boolean).join(" · ");
}
