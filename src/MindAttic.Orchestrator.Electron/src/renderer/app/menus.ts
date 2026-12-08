import type { MenuItemModel } from "@mindattic/electron-bridge";
import { platform } from "@mindattic/electron-react";
import { navigateTo, type CommandContribution, type MenuContribution } from "@mindattic/electron-shell";
import { openDashboardWindow } from "../dashboard/dashboardTabs";
import { openNewCliDialog } from "../dialogs/NewCliDialog";
import { openOpenProjectDialog, refreshProjects } from "../dialogs/OpenProjectDialog";
import { toggleCompact } from "../shell/PhoneLayout";
import { openRoute, panels, type PanelName } from "./routes";

/** The command that opens panel `name`. */
export const panelCommandId = (name: PanelName) => `orchestrator.panel.${name}`;

/** One command per panel: the palette lists them and the menus run them. */
export const commands: readonly CommandContribution[] = [
  ...(Object.keys(panels) as PanelName[]).map((name) => ({
    id: panelCommandId(name),
    title: panels[name],
    category: "Panels",
    run: () => {
      openRoute({ kind: "panel", name });
    },
  })),
  {
    id: "orchestrator.newCli",
    title: "New CLI…",
    category: "Dashboard",
    accelerator: "CmdOrCtrl+Shift+N",
    run: openNewCliDialog,
  },
  {
    id: "orchestrator.project.open",
    title: "Open Project…",
    category: "Projects",
    run: () => {
      openOpenProjectDialog();
    },
  },
  { id: "orchestrator.projects.refresh", title: "Refresh projects", category: "Git", run: refreshProjects },
  { id: "orchestrator.layout.compact", title: "Compact layout", category: "Dashboard", run: toggleCompact },
  {
    id: "orchestrator.dashboard.window",
    title: "Dashboard window",
    category: "Dashboard",
    run: () => {
      const shell = platform();
      return openDashboardWindow(
        navigateTo,
        shell.capabilities.secondaryWindows ? shell.openWindow?.bind(shell) : undefined,
      );
    },
  },
];

const panelItem = (name: PanelName, label: string = panels[name]): MenuItemModel => ({
  id: panelCommandId(name),
  label,
});

/** An item whose action lands with its own ticket; shown disabled so the menu reads as WPF's. */
const pendingItem = (id: string, label: string): MenuItemModel => ({ id, label, enabled: false });

const separator: MenuItemModel = { type: "separator" };

const menu = (id: string, label: string, order: number, submenu: readonly MenuItemModel[]): MenuContribution => ({
  id,
  order,
  item: { label, submenu },
});

/** WPF's menu bar (MainWindow.MainMenu.cs): Dashboard, Projects, Git, Settings, Shells. */
export const menus: readonly MenuContribution[] = [
  menu("orchestrator.dashboard", "Dashboard", 10, [
    { id: "orchestrator.newCli", label: "New CLI…" },
    { id: "orchestrator.dashboard.window", label: "Dashboard window" },
    panelItem("inbox"),
    panelItem("notifications"),
    panelItem("plans"),
    panelItem("users"),
    { id: "shell.openSettings", label: "Settings" },
    separator,
    { id: "shell.about", label: "About" },
  ]),
  menu("orchestrator.projects", "Projects", 20, [{ id: "orchestrator.project.open", label: "Open Project…" }]),
  menu("orchestrator.git", "Git", 30, [
    pendingItem("orchestrator.commit.start", "Commit and push projects…"),
    { id: "orchestrator.projects.refresh", label: "Refresh projects" },
    pendingItem("orchestrator.commit.all", "Commit + push all dirty projects…"),
  ]),
  menu("orchestrator.settings", "Settings", 40, [
    { id: "shell.openSettings", label: "Vault" },
    panelItem("users", "Users…"),
  ]),
  menu("orchestrator.shells", "Shells", 50, [
    pendingItem("orchestrator.shell.cmd", "Command Prompt (Admin)"),
    pendingItem("orchestrator.shell.powershell", "PowerShell (Admin)"),
  ]),
];
