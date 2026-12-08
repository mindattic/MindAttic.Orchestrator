import { toast } from "@mindattic/electron-react";
import type { AboutInfo } from "@mindattic/electron-shell";
import { useEffect } from "react";
import { workspaceRootOf, type AdminShell } from "../../shared/adminShell";
import { host } from "../host";
import type { HostInfo } from "../hostInfo";
import { orchestratorNative } from "../native";
import { carryOut } from "./hostInstruction";

/**
 * Why each menu item WPF's MainMenu has is disabled here: its action needs a page or a host-run command that hasn't
 * come to Electron yet (each names the ticket that brings it).
 */
export const pendingReasons = {
  teamWall: "The team wall comes to Electron with M.ORCH-T3738.",
  quickLoadAll: "Quick Load All still runs in WPF's dashboard only (M.ORCH-T4082).",
  projectSettings: "Project settings, Provider and Model need commands in Core (M.ORCH-T4083).",
} as const;

/** Dashboard > About's version line, as WPF's AboutText: "v884 (Release)", or undefined before host.info arrives. */
export function aboutVersion(info: Pick<HostInfo, "appVersion" | "build"> | undefined): string | undefined {
  return info?.appVersion ? `${info.appVersion} (${info.build})` : undefined;
}

let info: HostInfo | undefined;

/** The kit About page's facts: its version is read when the page shows, so it follows UiHost's host.info. */
export const aboutInfo: AboutInfo = {
  get version() {
    return aboutVersion(info);
  },
  description: "Runs the work: every login's CLIs, their pacing and the queue.",
  copyright: "© 2026 MindAttic",
};

interface MenuCalls {
  readonly roadmap: () => Promise<boolean>;
  readonly ticketsApp: () => Promise<boolean>;
  readonly restartDaemon: () => Promise<boolean>;
  readonly quickSaveAll: () => Promise<boolean>;
  readonly vault: () => Promise<boolean>;
  readonly root: string | undefined;
}

let calls: MenuCalls | undefined;

const notConnected = () => {
  toast({ kind: "warning", title: "Not connected", message: "The dashboard isn't connected to UiHost yet." });
  return false;
};

/** Dashboard > Roadmap: Core's openRoadmap, carried out by Main (Tickets Desktop's Roadmap). */
export const showRoadmap = (): Promise<boolean> => calls?.roadmap() ?? Promise.resolve(notConnected());

/** Dashboard > Open Tickets: Core's openTicketsApp, carried out by Main. */
export const openTicketsApp = (): Promise<boolean> => calls?.ticketsApp() ?? Promise.resolve(notConnected());

/** Shells > Restart Daemon, and the tray's: cmd.daemon.restart, which Core carries out (starts the daemon when none runs). */
export const restartDaemon = (): Promise<boolean> => calls?.restartDaemon() ?? Promise.resolve(notConnected());

/** Dashboard > Quick Save All: cmd.sessions.quickSaveAll, which Core runs and reports in a toast; false when one is running. */
export const quickSaveAll = (): Promise<boolean> => calls?.quickSaveAll() ?? Promise.resolve(notConnected());

/** Settings > Vault: cmd.settings.openVault, MindAttic.Vault.Desktop at the Orchestrator tab; says so when it didn't open. */
export async function openVault(): Promise<boolean> {
  if (!calls) return notConnected();
  const opened = await calls.vault();
  if (!opened)
    toast({
      kind: "warning",
      title: "Vault didn't open",
      message: "The settings live in MindAttic Vault, and MindAttic.Vault.Desktop isn't installed or couldn't be opened.",
    });
  return opened;
}

/** Shells > Command Prompt or PowerShell (Admin): Main starts it elevated in the workspace root. */
export async function openAdminShell(exe: AdminShell): Promise<boolean> {
  const root = calls?.root;
  const open = orchestratorNative()?.openAdminShell;
  let error: string | null;
  if (!root) error = "The workspace root isn't known until the project roster is read.";
  else if (!open) error = "This window can't start a shell.";
  else {
    try {
      error = await open(exe, root);
    } catch (thrown) {
      error = thrown instanceof Error ? thrown.message : String(thrown);
    }
  }
  if (error) toast({ kind: "warning", title: "Couldn't open the shell", message: error });
  return !error;
}

/** Gives the menu's commands the host calls and slices they need; renders nothing (a status item, so it has the host). */
export function MainMenuHost() {
  const roadmap = host.useHostCall("cmd.roadmap.show");
  const ticketsApp = host.useHostCall("cmd.tickets.app");
  const daemon = host.useHostCall("cmd.daemon.restart");
  const saveAll = host.useHostCall("cmd.sessions.quickSaveAll");
  const vault = host.useHostCall("cmd.settings.openVault");
  const projects = host.useHostState("projects");
  const hostInfo = host.useHostState("host.info");
  useEffect(() => {
    info = hostInfo;
  }, [hostInfo]);
  useEffect(() => {
    const own: MenuCalls = {
      roadmap: () => roadmap.call({}).then(carryOut),
      ticketsApp: () => ticketsApp.call({}).then(carryOut),
      restartDaemon: () => daemon.call({}).then((ok) => ok === true),
      quickSaveAll: () => saveAll.call({}).then((ok) => ok === true),
      vault: () => vault.call({}).then((ok) => ok === true),
      root: workspaceRootOf(projects?.projects.filter((p) => !p.notCloned).map((p) => p.path) ?? []),
    };
    calls = own;
    return () => {
      if (calls === own) calls = undefined;
    };
  }, [roadmap, ticketsApp, daemon, saveAll, vault, projects]);
  return null;
}
