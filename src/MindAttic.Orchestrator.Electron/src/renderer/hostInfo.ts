import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** UiHost's `host.info` state, typed by the Orchestrator contract. */
export type HostInfo = StateOf<typeof contract, "host.info">;

/**
 * Whether the backend's OS has a Windows-only feature (M.ORCH-T3956, M.ORCH-T4644): `registry`, `virtualDesktops`, `desktopPin`,
 * `timelapse`, `pagefile` or `windowHygiene`. False until host.info arrives, and on a backend too old to send the list.
 */
export function hasCapability(info: Pick<HostInfo, "capabilities"> | undefined, name: string): boolean {
  // An older UiHost sends no list at all: the type says it's there, so read it as possibly missing, or the renderer throws
  // and shows nothing.
  const list: readonly string[] | undefined = info?.capabilities;
  return list?.includes(name) ?? false;
}

export type HostShell = HostInfo["shells"][number];

/**
 * The shells the backend's TermHost offers, its default first (M.ORCH-T4662): none until host.info arrives, and none on a
 * backend too old to send the list.
 */
export function hostShells(info: Pick<HostInfo, "shells"> | undefined): readonly HostShell[] {
  // An older UiHost sends no list at all: read it as possibly missing, as hasCapability does.
  const list: readonly HostShell[] | undefined = info?.shells;
  return list ?? [];
}

/**
 * The shells the Shells menu and New CLI list (M.ORCH-T4663): only those whose command is a whole Unix path, so only off
 * Windows, where Windows keeps its admin shells.
 */
export const listedShells = (info: Pick<HostInfo, "shells"> | undefined): readonly HostShell[] =>
  hostShells(info).filter((shell) => shell.command.startsWith("/"));

/** "v884 · Release · node 1a2b" (the node part only when this machine is enrolled in a mesh). */
export function describeHostInfo(info: HostInfo): string {
  return [info.appVersion, info.build, ...(info.nodeId ? [`node ${info.nodeId}`] : [])].join(" · ");
}

/** How the shell hosting the renderer shows in its window's title (M.ORCH-T4299). */
export interface WindowTitleShell {
  /** The shell's name in the title, e.g. "Electron". */
  readonly platform: string;
  /** Sets the window's title. Default: document.title, which Electron's window follows. */
  readonly apply?: (title: string) => void;
}

let titleShell: WindowTitleShell | undefined;

export function setWindowTitleShell(shell: WindowTitleShell | undefined): void {
  titleShell = shell;
}

export function windowTitleShell(): WindowTitleShell | undefined {
  return titleShell;
}

/** "MindAttic Orchestrator v884 (Electron)"; without the version before host.info arrives. */
export function windowTitle(info: Pick<HostInfo, "appVersion"> | undefined, platform: string): string {
  return ["MindAttic Orchestrator", ...(info ? [info.appVersion] : []), `(${platform})`].join(" ");
}
