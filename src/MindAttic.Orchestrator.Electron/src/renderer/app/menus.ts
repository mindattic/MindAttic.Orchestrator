import type { MenuItemModel } from "@mindattic/electron-bridge";
import { platform } from "@mindattic/electron-react";
import { navigateTo, type CommandContribution, type MenuContribution } from "@mindattic/electron-shell";
import { openDashboardWindow } from "../dashboard/dashboardTabs";
import { COMMIT_PROJECTS_TIP } from "../dialogs/commit";
import { startCommit } from "../dialogs/CommitProjectsDialog";
import { openNewCliDialog } from "../dialogs/NewCliDialog";
import { openOpenProjectDialog, refreshProjects } from "../dialogs/OpenProjectDialog";
import { nativeCapabilities } from "../native";
import { toggleCompact } from "../shell/PhoneLayout";
import {
  cliShown,
  jumpToWaiting,
  quicksaveShownCli,
  renameShownCli,
  resetZoom,
  stepCli,
  stepLogin,
  toggleBroadcast,
  zoomAvailable,
  zoomBy,
} from "./keymap";
import {
  openAdminShell,
  openProjectSettings,
  openTicketsApp,
  openVault,
  pendingReasons,
  quickLoadAll,
  quickSaveAll,
  restartDaemon,
  showRoadmap,
} from "./mainMenu";
import { MODEL_MENU_ID, PROVIDER_MENU_ID } from "./providers";
import { openRoute, panels, type PanelName } from "./routes";

/** The command that opens panel `name`. */
export const panelCommandId = (name: PanelName) => `orchestrator.panel.${name}`;

/** Whether the shell this runs in can start an elevated shell; the Shells menu's (Admin) items show only then. */
const adminShell = (): boolean => nativeCapabilities().adminShell;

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
  {
    id: "orchestrator.projects.refresh",
    title: "Refresh projects",
    category: "Git",
    accelerator: "F5",
    run: refreshProjects,
  },
  {
    id: "orchestrator.commit.start",
    title: "Commit and push projects…",
    category: "Git",
    run: () => {
      startCommit();
    },
  },
  {
    id: "orchestrator.commit.all",
    title: "Commit + push all dirty projects…",
    category: "Git",
    run: () => {
      startCommit(true);
    },
  },
  {
    id: "orchestrator.login.next",
    title: "Next login",
    category: "Dashboard",
    accelerator: "Ctrl+Tab",
    run: () => {
      stepLogin(1);
    },
  },
  {
    id: "orchestrator.login.previous",
    title: "Previous login",
    category: "Dashboard",
    accelerator: "Ctrl+Shift+Tab",
    run: () => {
      stepLogin(-1);
    },
  },
  {
    id: "orchestrator.cli.next",
    title: "Next CLI",
    category: "Dashboard",
    accelerator: "Ctrl+Right",
    run: () => {
      stepCli(1);
    },
  },
  {
    id: "orchestrator.cli.previous",
    title: "Previous CLI",
    category: "Dashboard",
    accelerator: "Ctrl+Left",
    run: () => {
      stepCli(-1);
    },
  },
  {
    id: "orchestrator.cli.waiting",
    title: "Jump to the next waiting CLI",
    category: "Dashboard",
    accelerator: "Ctrl+J",
    run: jumpToWaiting,
  },
  {
    id: "orchestrator.cli.rename",
    title: "Rename CLI tab…",
    category: "Dashboard",
    accelerator: "F2",
    when: cliShown,
    run: renameShownCli,
  },
  {
    id: "orchestrator.cli.broadcast",
    title: "Pause or resume broadcast",
    category: "Dashboard",
    accelerator: "Ctrl+Shift+B",
    when: cliShown,
    run: toggleBroadcast,
  },
  {
    id: "orchestrator.sessions.quickSaveAll",
    title: "Quick Save All",
    category: "Dashboard",
    run: () => void quickSaveAll(),
  },
  {
    id: "orchestrator.sessions.quickLoadAll",
    title: "Quick Load All",
    category: "Dashboard",
    run: () => void quickLoadAll(),
  },
  {
    id: "orchestrator.sessions.quicksaveShown",
    title: "Quicksave shown CLI",
    category: "Dashboard",
    enabled: cliShown,
    run: quicksaveShownCli,
  },
  {
    id: "orchestrator.zoom.in",
    title: "Zoom in",
    category: "View",
    accelerator: "CmdOrCtrl+=",
    when: zoomAvailable,
    run: () => zoomBy(1),
  },
  {
    id: "orchestrator.zoom.out",
    title: "Zoom out",
    category: "View",
    accelerator: "CmdOrCtrl+-",
    when: zoomAvailable,
    run: () => zoomBy(-1),
  },
  {
    id: "orchestrator.zoom.reset",
    title: "Reset zoom",
    category: "View",
    accelerator: "CmdOrCtrl+0",
    when: zoomAvailable,
    run: resetZoom,
  },
  { id: "orchestrator.roadmap", title: "Roadmap", category: "Dashboard", run: () => void showRoadmap() },
  { id: "orchestrator.tickets.app", title: "Open Tickets", category: "Dashboard", run: () => void openTicketsApp() },
  { id: "orchestrator.daemon.restart", title: "Restart Daemon", category: "Dashboard", run: () => void restartDaemon() },
  { id: "orchestrator.settings.vault", title: "Open MindAttic Vault", category: "Settings", run: () => void openVault() },
  {
    id: "orchestrator.project.settings",
    title: "Project settings",
    category: "Settings",
    enabled: cliShown,
    run: () => void openProjectSettings(),
  },
  {
    id: "orchestrator.shell.cmd",
    title: "Command Prompt (Admin)",
    category: "Shells",
    when: adminShell,
    run: () => void openAdminShell("cmd.exe"),
  },
  {
    id: "orchestrator.shell.powershell",
    title: "PowerShell (Admin)",
    category: "Shells",
    when: adminShell,
    run: () => void openAdminShell("powershell.exe"),
  },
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

/** An item whose action lands with its own ticket; shown disabled, its reason as the tooltip, so the menu reads as WPF's. */
const pendingItem = (id: string, label: string, toolTip?: string): MenuItemModel => ({
  id,
  label,
  enabled: false,
  ...(toolTip ? { toolTip } : {}),
});

const separator: MenuItemModel = { type: "separator" };

const menu = (id: string, label: string, order: number, submenu: readonly MenuItemModel[]): MenuContribution => ({
  id,
  order,
  item: { label, submenu },
});

/** WPF's menu bar (MainWindow.MainMenu.cs): Dashboard, Projects, Git, Settings, Shells. */
export const menus: readonly MenuContribution[] = [
  menu("orchestrator.dashboard", "Dashboard", 10, [
    { id: "orchestrator.newCli", label: "New CLI…", toolTip: "Start a CLI on any machine, login and repo" },
    pendingItem("orchestrator.teamWall", "Team Wall", pendingReasons.teamWall),
    panelItem("inbox"),
    panelItem("notifications"),
    panelItem("plans"),
    { id: "orchestrator.roadmap", label: "Roadmap" },
    { id: "orchestrator.tickets.app", label: "Open Tickets" },
    panelItem("users"),
    { id: "shell.openSettings", label: "Settings" },
    { id: "orchestrator.dashboard.window", label: "Dashboard window" },
    separator,
    { id: "orchestrator.sessions.quickSaveAll", label: "Quick Save All" },
    { id: "orchestrator.sessions.quicksaveShown", label: "Quicksave shown CLI" },
    { id: "orchestrator.sessions.quickLoadAll", label: "Quick Load All" },
    separator,
    { id: "shell.about", label: "About" },
  ]),
  menu("orchestrator.projects", "Projects", 20, [{ id: "orchestrator.project.open", label: "Open Project…" }]),
  menu("orchestrator.git", "Git", 30, [
    { id: "orchestrator.commit.start", label: "Commit and push projects…", toolTip: COMMIT_PROJECTS_TIP },
    { id: "orchestrator.projects.refresh", label: "Refresh projects" },
    { id: "orchestrator.commit.all", label: "Commit + push all dirty projects…" },
  ]),
  menu("orchestrator.settings", "Settings", 40, [
    { id: "orchestrator.settings.vault", label: "Vault", toolTip: "The Orchestrator's settings in MindAttic Vault" },
    panelItem("users", "Users…"),
    panelItem("orgs", "Organizations and billing…"),
    panelItem("pacing", "Pacing and allocation…"),
    panelItem("guard", "Memory guard…"),
    {
      id: "orchestrator.project.settings",
      label: "Project settings",
      toolTip: "The Launcher's settings file for the shown CLI's project",
    },
    separator,
    { id: PROVIDER_MENU_ID, label: "Provider", toolTip: "Which agent CLI Add opens General Prompt and projects on" },
    { id: MODEL_MENU_ID, label: "Model", toolTip: "The model each provider runs: saved to its Launcher command" },
  ]),
  menu("orchestrator.shells", "Shells", 50, [
    ...(adminShell()
      ? [
          { id: "orchestrator.shell.cmd", label: "Command Prompt (Admin)" },
          { id: "orchestrator.shell.powershell", label: "PowerShell (Admin)" },
          separator,
        ]
      : []),
    { id: "orchestrator.daemon.restart", label: "Restart Daemon" },
  ]),
  {
    id: "orchestrator.help.shortcuts",
    parent: "shell.help",
    item: { id: "shell.showCommands", label: "Keyboard shortcuts" },
  },
];
