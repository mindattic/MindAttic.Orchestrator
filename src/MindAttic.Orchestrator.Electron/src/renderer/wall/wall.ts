import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import type { OrchestratorRoute } from "../../shared/deeplink";
import type { TabEntry, TabsSlice } from "../tabs/tabStrip";

/** UiHost's `wall` state: the screen text of the tabs cmd.wall.watch named (Core's WallModel). */
export type WallSlice = StateOf<typeof contract, "wall">;
export type WallSnapshot = WallSlice["tiles"][number];

/** One CLI on the wall: its tab, whose it is, and whether it waits on the person. */
export interface WallEntry {
  readonly tab: TabEntry;
  readonly login: string;
  readonly needsYou: boolean;
}

/** The most text rows a tile shows: the bottom of a terminal's screen, a chat's last assistant lines. */
export const TILE_ROWS = 12;

/** How long the visible tiles must hold still before the wall names them again with cmd.wall.watch. */
export const WATCH_SETTLE_MS = 150;

/** A CLI waits on the person when its tab or its last snapshot says it is asking. */
export const needsYou = (tab: TabEntry, snapshot: WallSnapshot | undefined): boolean =>
  tab.status === "asking" || snapshot?.asking === true;

/** Every CLI of every login and node in the tabs slice, those waiting on the person first, each group in tab order. */
export function wallEntries(
  tabs: TabsSlice | undefined,
  snapshots: ReadonlyMap<string, WallSnapshot>,
): WallEntry[] {
  const all = (tabs?.logins ?? []).flatMap((entry) =>
    entry.tabs.map((tab) => ({ tab, login: entry.login, needsYou: needsYou(tab, snapshots.get(tab.id)) })),
  );
  return [...all.filter((entry) => entry.needsYou), ...all.filter((entry) => !entry.needsYou)];
}

/** The wall slice's tiles by tab id. */
export function snapshotsById(slice: WallSlice | undefined): Map<string, WallSnapshot> {
  return new Map((slice?.tiles ?? []).map((tile) => [tile.tabId, tile]));
}

/** What cmd.wall.watch should name: the tiles on screen, in wall order; none while the window is hidden. */
export function watchList(entries: readonly WallEntry[], visible: ReadonlySet<string>, hidden: boolean): string[] {
  return hidden ? [] : entries.filter((entry) => visible.has(entry.tab.id)).map((entry) => entry.tab.id);
}

/** Whether two watch lists name the same tabs, in any order. */
export function sameList(a: readonly string[], b: readonly string[]): boolean {
  const named = new Set(a);
  return a.length === b.length && b.every((id) => named.has(id));
}

/** A tile's text: the last TILE_ROWS rows of its snapshot; none until it has been read. */
export const tileLines = (snapshot: WallSnapshot | undefined): readonly string[] =>
  snapshot ? snapshot.lines.slice(-TILE_ROWS) : [];

/** A tile's state line, as its tab names it, with waiting on the person said plainly. */
export function stateText(entry: WallEntry): string {
  if (entry.needsYou) return "Needs you";
  switch (entry.tab.status) {
    case "busy":
      return "Working";
    case "goal":
      return "On a goal";
    case "locked":
      return "Locked";
    case "disabled":
      return "Disabled";
    default:
      return "Idle";
  }
}

/** A tile's second line: whose it is, its repo and the node it runs on. */
export const tileSubtitle = (entry: WallEntry): string =>
  [entry.login || "Global", entry.tab.repo, entry.tab.node].filter(Boolean).join(" · ");

/** Where a click on a tile goes: its tab's page. */
export const tileRoute = (entry: WallEntry): OrchestratorRoute => ({ kind: "cli", tabId: entry.tab.id });
