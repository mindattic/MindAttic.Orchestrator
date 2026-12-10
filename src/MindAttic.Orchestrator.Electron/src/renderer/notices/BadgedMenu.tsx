import { ShellContext, TitleBarMenu, useShell } from "@mindattic/electron-shell";
import { useMemo, useSyncExternalStore } from "react";
import { hostShellId, withHostShells } from "../app/hostShells";
import { chooseProvider, openHostShell } from "../app/mainMenu";
import { panelCommandId } from "../app/menus";
import { providerChoices, providerPicks, subscribeProviderChoices, withProviderMenus } from "../app/providers";
import { host } from "../host";
import { listedShells } from "../hostInfo";
import { badgeMenuItem } from "./inbox";

/**
 * The TitleBar's menu with WPF's "Inbox (3)" and "Notifications (2)": the kit's TitleBarMenu over the registry's menus
 * relabelled from the inbox and notifications slices, so the native menus get the same labels. The kit builds its menu
 * once from the registry (M.COMP-T535 asks it for run-time labels), hence the registry swapped under it. Settings >
 * Provider and Model get their checkable submenus the same way, from cmd.providers.list's answer (M.ORCH-T4083), with a
 * command for each pick. Off Windows the Shells menu lists the TermHost's shells ahead of Restart Daemon (M.ORCH-T4663).
 */
export function BadgedMenu() {
  const shell = useShell();
  const inbox = host.useHostState("inbox")?.badge;
  const notifications = host.useHostState("notifications")?.badge;
  const choices = useSyncExternalStore(subscribeProviderChoices, providerChoices);
  const info = host.useHostState("host.info");
  const badged = useMemo(() => {
    const badges = { [panelCommandId("inbox")]: inbox, [panelCommandId("notifications")]: notifications };
    const picks = choices ? providerPicks(choices) : [];
    const shells = listedShells(info);
    return {
      ...shell,
      registry: {
        ...shell.registry,
        commands: [
          ...shell.registry.commands,
          ...picks.map((pick) => ({
            id: pick.id,
            title: pick.id,
            source: "orchestrator",
            run: () => void chooseProvider(pick),
          })),
          ...shells.map((shell) => ({
            id: hostShellId(shell),
            title: shell.name,
            source: "orchestrator",
            run: () => void openHostShell(shell),
          })),
        ],
        menus: shell.registry.menus.map((menu) => ({
          ...menu,
          item: withHostShells(withProviderMenus(badgeMenuItem(menu.item, badges), choices), shells),
        })),
      },
    };
  }, [shell, inbox, notifications, choices, info]);
  return (
    <ShellContext.Provider value={badged}>
      <TitleBarMenu />
    </ShellContext.Provider>
  );
}
