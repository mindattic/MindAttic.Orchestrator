import type { MenuItemModel } from "@mindattic/electron-bridge";
import type { HostShell } from "../hostInfo";
import type { NewCliParams } from "../dialogs/newCli";

/** Shells > Restart Daemon, which the TermHost's shells go ahead of. */
export const RESTART_DAEMON_ID = "orchestrator.daemon.restart";

/** A TermHost shell's item and command id in the Shells menu. */
export const hostShellId = (shell: Pick<HostShell, "name">): string => `orchestrator.shell.host.${shell.name}`;

/** The Shells menu's items for the TermHost's shells (M.ORCH-T4663): one per shell, then a separator; none for none. */
export function hostShellItems(shells: readonly HostShell[]): MenuItemModel[] {
  if (shells.length === 0) return [];
  return [
    ...shells.map((shell) => ({ id: hostShellId(shell), label: shell.name, toolTip: shell.command })),
    { type: "separator" as const },
  ];
}

/** `item` with the TermHost's shells ahead of Restart Daemon, anywhere under it; as it was when there are none. */
export function withHostShells(item: MenuItemModel, shells: readonly HostShell[]): MenuItemModel {
  if (shells.length === 0 || !item.submenu) return item;
  const at = item.submenu.findIndex((child) => child.id === RESTART_DAEMON_ID);
  if (at < 0) return { ...item, submenu: item.submenu.map((child) => withHostShells(child, shells)) };
  return { ...item, submenu: [...item.submenu.slice(0, at), ...hostShellItems(shells), ...item.submenu.slice(at)] };
}

/** cmd.cli.new's params for a shell: its command run in `folder` on no login, its tab titled its name. */
export const hostShellParams = (shell: HostShell, folder: string): NewCliParams => ({
  login: "",
  repo: folder,
  commandLine: shell.command,
  title: shell.name,
});
