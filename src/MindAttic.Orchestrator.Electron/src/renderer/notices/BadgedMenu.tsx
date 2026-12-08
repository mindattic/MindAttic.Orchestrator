import { ShellContext, TitleBarMenu, useShell } from "@mindattic/electron-shell";
import { useMemo } from "react";
import { panelCommandId } from "../app/menus";
import { host } from "../host";
import { badgeMenuItem } from "./inbox";

/**
 * The TitleBar's menu with WPF's "Inbox (3)" and "Notifications (2)": the kit's TitleBarMenu over the registry's menus
 * relabelled from the inbox and notifications slices, so the native menus get the same labels. The kit builds its menu
 * once from the registry (M.COMP-T535 asks it for run-time labels), hence the registry swapped under it.
 */
export function BadgedMenu() {
  const shell = useShell();
  const inbox = host.useHostState("inbox")?.badge;
  const notifications = host.useHostState("notifications")?.badge;
  const badged = useMemo(() => {
    const badges = { [panelCommandId("inbox")]: inbox, [panelCommandId("notifications")]: notifications };
    return {
      ...shell,
      registry: {
        ...shell.registry,
        menus: shell.registry.menus.map((menu) => ({ ...menu, item: badgeMenuItem(menu.item, badges) })),
      },
    };
  }, [shell, inbox, notifications]);
  return (
    <ShellContext.Provider value={badged}>
      <TitleBarMenu />
    </ShellContext.Provider>
  );
}
