import type { DropPosition } from "@mindattic/electron-react";
import {
  rowOfKey,
  type SidebarLogin,
  type SidebarMachine,
  type SidebarNode,
  type SidebarRow,
} from "../sidebar/sidebarNodes";
import type { TabEntry } from "./tabStrip";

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
    case "chat":
    case "generalPrompt":
    case "add":
      return { machine: row.machine, login: row.login };
    default:
      return undefined;
  }
}

const sameEmail = (a: string, b: string): boolean => a.toLowerCase() === b.toLowerCase();

/**
 * Tab `tabId` (on this machine's login `fromLogin`) dropped on login `to`: another login here moves the CLI; another machine's
 * login takes nothing, since a CLI runs on the machine whose UI started it (owner, 2026-12-12, M.ORCH-T4891); nor does its own
 * login or a locked login (which opens no CLI).
 */
export function tabDropPlan(tabId: string, fromLogin: string, to: DropLogin | undefined): DropPlan {
  if (!to || to.login.locked) return REJECTED;
  if (!to.machine.isThis) return REJECTED;
  if (sameEmail(to.login.email, fromLogin)) return REJECTED;
  return { kind: "moveTab", params: { tabId, toLogin: to.login.email } };
}

/**
 * Who a CLI of login <paramref name="fromLogin"/> on <paramref name="machine"/> can be handed off to (M.ORCH-T5129): every other
 * login of that machine that isn't locked, in the sidebar's order; none on another machine, whose CLIs move from its own UI.
 */
export function handOffTargets(machine: SidebarMachine, fromLogin: string): DropLogin[] {
  if (!machine.isThis) return [];
  return machine.logins
    .filter((login) => !login.locked && !sameEmail(login.email, fromLogin))
    .map((login) => ({ machine, login }));
}

/** A hand-off target with how much of its week it has used (M.ORCH-T5130), and the menu words for it. */
export interface RankedHandOff extends DropLogin {
  readonly weeklyUsed: number | null;
  readonly label: string;
}

/**
 * <paramref name="targets"/> with the most weekly room first (M.ORCH-T5130), so work goes where it can still run: least used
 * first, unread ones after, ties by name. Each label names the person and their week ("Amy · wk 42%").
 */
export function rankedHandOffs(
  targets: readonly DropLogin[],
  weeklyUsedOf: (email: string) => number | null | undefined,
): RankedHandOff[] {
  const nameOf = (target: DropLogin) => target.login.name.trim() || target.login.email;
  return targets
    .map((target) => {
      const used = weeklyUsedOf(target.login.email);
      const weeklyUsed = typeof used === "number" && Number.isFinite(used) ? used : null;
      const label =
        weeklyUsed === null ? nameOf(target) : `${nameOf(target)} \u00B7 wk ${String(Math.round(weeklyUsed))}%`;
      return { ...target, weeklyUsed, label };
    })
    .sort(
      (a, b) =>
        (a.weeklyUsed ?? Number.POSITIVE_INFINITY) - (b.weeklyUsed ?? Number.POSITIVE_INFINITY) ||
        nameOf(a).localeCompare(nameOf(b)),
    );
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
