import type { ShellApi } from "@mindattic/electron-react";

// M.ORCH-T5461: the kit subscribes to menu commands once per native context menu (each sidebar row that has one) and again
// every time the menu bar's menus change, and each subscription put its own listener on the preload's ipcRenderer through
// contextBridge (MaxListenersExceededWarning at the 11th). The page takes one subscription and hands each command round
// itself, so the preload holds one listener however many menus there are, and no function crosses the bridge on a re-subscribe.

type Menus = NonNullable<ShellApi["menus"]>;
type Listener = Parameters<Menus["onMenuCommand"]>[0];

/** <paramref name="shell"/> with its menu commands shared out from one subscription; unchanged when it has no native menus. */
export function shareMenuCommands(shell: ShellApi): ShellApi {
  const menus = shell.capabilities.nativeMenus ? shell.menus : undefined;
  if (!menus) return shell;
  const listeners = new Set<{ readonly listener: Listener }>();
  let subscribed = false;
  const onMenuCommand: Menus["onMenuCommand"] = (listener) => {
    const entry = { listener };
    listeners.add(entry);
    if (!subscribed) {
      subscribed = true;
      menus.onMenuCommand((command) => {
        // A copy: a command that opens or closes a menu changes the listeners while they are being told.
        for (const each of [...listeners]) {
          try {
            each.listener(command);
          } catch (error) {
            console.error(`Menu command "${command.id}" failed.`, error);
          }
        }
      });
    }
    return () => {
      listeners.delete(entry);
    };
  };
  return {
    ...shell,
    menus: {
      setMenus: (update) => menus.setMenus(update),
      popupContextMenu: (request) => menus.popupContextMenu(request),
      onMenuCommand,
    },
  };
}
