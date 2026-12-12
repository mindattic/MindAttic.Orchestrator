import { toast } from "@mindattic/electron-react";
import type { AboutInfo } from "@mindattic/electron-shell";
import { useCallback, useEffect } from "react";
import { workspaceRootOf, type AdminShell } from "../../shared/adminShell";
import type { AppBuild } from "../../shared/appBuild";
import { host } from "../host";
import type { HostInfo, HostShell } from "../hostInfo";
import type { NewCliParams } from "../dialogs/newCli";
import { orchestratorNative } from "../native";
import { carryOut } from "./hostInstruction";
import { hostShellParams } from "./hostShells";
import { shownTabId } from "./keymap";
import { setProviderChoices, type ProviderPick } from "./providers";

/**
 * Dashboard > About's version line, as WPF's AboutText: this app's own vN and build ("v884 (Release)"), then UiHost's when
 * it differs (M.ORCH-T4566: each is reinstalled only when changed). Unpackaged, the app has no vN of its own, so UiHost's
 * stands in; undefined while neither is known.
 */
export function aboutVersion(
  info: Pick<HostInfo, "appVersion" | "build"> | undefined,
  own?: AppBuild,
): string | undefined {
  const host = info?.appVersion ? `${info.appVersion} (${info.build})` : undefined;
  if (!own) return host;
  const version = own.version ?? info?.appVersion;
  if (!version) return undefined;
  const mine = `${version} (${own.build})`;
  return own.version && host && host !== mine ? `${mine} · UiHost ${host}` : mine;
}

let info: HostInfo | undefined;
let own: AppBuild | undefined;

/** The kit About page's facts: its version is read when the page shows, so it follows host.info and Main's appBuild. */
export const aboutInfo: AboutInfo = {
  get version() {
    return aboutVersion(info, own);
  },
  description: "Runs the work: every login's CLIs, their pacing and the queue.",
  copyright: "© 2026 MindAttic",
};

interface MenuCalls {
  readonly roadmap: () => Promise<boolean>;
  readonly ticketsApp: () => Promise<boolean>;
  readonly restartDaemon: () => Promise<boolean>;
  readonly quickSaveAll: () => Promise<boolean>;
  readonly allToChat: () => Promise<string | undefined>;
  readonly quickLoadAll: () => Promise<boolean>;
  readonly vault: () => Promise<boolean>;
  readonly pick: (pick: ProviderPick) => Promise<boolean>;
  readonly loadProviders: () => Promise<void>;
  readonly projectSettings: (tabId: string) => Promise<{ opened: boolean; reason?: string } | undefined>;
  readonly root: string | undefined;
  readonly newCli: (params: NewCliParams) => Promise<boolean>;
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

/** Dashboard > Open every CLI as a chat: cmd.cli.allToChat (M.ORCH-T4865), its answer shown in a toast. */
export const allToChat = async (): Promise<boolean> => {
  if (!calls) return notConnected();
  const said = await calls.allToChat();
  toast({ kind: said === undefined ? "warning" : "info", title: "Open every CLI as a chat", message: said ?? "UiHost didn't answer; the log says why." });
  return said !== undefined;
};

/** Dashboard > Quick Save All: cmd.sessions.quickSaveAll, which Core runs and reports in a toast; false when one is running. */
export const quickSaveAll = (): Promise<boolean> => calls?.quickSaveAll() ?? Promise.resolve(notConnected());

/** Dashboard > Quick Load All: cmd.sessions.quickLoadAll, which Core runs and reports in a toast; false when one is running. */
export const quickLoadAll = (): Promise<boolean> => calls?.quickLoadAll() ?? Promise.resolve(notConnected());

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

/**
 * Settings > Provider or Model: cmd.providers.setDefault or setModel for the pick, then the providers read again so the
 * menu's checks are the Launcher's. A model that couldn't be written says so; the provider already chosen changes nothing.
 */
export async function chooseProvider(pick: ProviderPick): Promise<boolean> {
  if (!calls) return notConnected();
  const { pick: send, loadProviders } = calls;
  const done = await send(pick);
  if (!done && pick.call === "setModel")
    toast({
      kind: "warning",
      title: "Model not saved",
      message: `${pick.provider}'s Launcher command wasn't changed; the log says why.`,
    });
  await loadProviders();
  return done;
}

/** Settings > Project settings: cmd.project.settings for the shown CLI's tab; its reason when it didn't open. */
export async function openProjectSettings(): Promise<boolean> {
  if (!calls) return notConnected();
  const tabId = shownTabId();
  if (!tabId) return false;
  const answer = await calls.projectSettings(tabId);
  if (!answer?.opened)
    toast({
      kind: "warning",
      title: "Project settings didn't open",
      message: answer?.reason ?? "UiHost didn't answer.",
    });
  return answer?.opened === true;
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

/** Shells > a TermHost shell off Windows (M.ORCH-T4663): cmd.cli.new runs its command in the workspace root, titled its name. */
export async function openHostShell(shell: HostShell): Promise<boolean> {
  if (!calls) return notConnected();
  const error = !calls.root
    ? "The workspace root isn't known until the project roster is read."
    : (await calls.newCli(hostShellParams(shell, calls.root)))
      ? undefined
      : `${shell.name} didn't start; the log says why.`;
  if (error) toast({ kind: "warning", title: "Couldn't open the shell", message: error });
  return !error;
}

/** Gives the menu's commands the host calls and slices they need; renders nothing (a status item, so it has the host). */
export function MainMenuHost() {
  const roadmap = host.useHostCall("cmd.roadmap.show");
  const ticketsApp = host.useHostCall("cmd.tickets.app");
  const daemon = host.useHostCall("cmd.daemon.restart");
  const saveAll = host.useHostCall("cmd.sessions.quickSaveAll");
  const toChats = host.useHostCall("cmd.cli.allToChat");
  const loadAll = host.useHostCall("cmd.sessions.quickLoadAll");
  const vault = host.useHostCall("cmd.settings.openVault");
  const { call: listProviders } = host.useHostCall("cmd.providers.list");
  const { call: setDefault } = host.useHostCall("cmd.providers.setDefault");
  const { call: setModel } = host.useHostCall("cmd.providers.setModel");
  const { call: projectSettings } = host.useHostCall("cmd.project.settings");
  const { call: newCli } = host.useHostCall("cmd.cli.new");
  const loadProviders = useCallback(async () => {
    const answer = await listProviders({});
    if (answer) setProviderChoices(answer);
  }, [listProviders]);
  useEffect(() => {
    const load = () => void loadProviders();
    load();
    window.addEventListener("focus", load);
    return () => {
      window.removeEventListener("focus", load);
    };
  }, [loadProviders]);
  const projects = host.useHostState("projects");
  const hostInfo = host.useHostState("host.info");
  useEffect(() => {
    info = hostInfo;
  }, [hostInfo]);
  useEffect(() => {
    void orchestratorNative()
      ?.appBuild?.()
      .then((build) => {
        own = build;
      });
  }, []);
  useEffect(() => {
    const own: MenuCalls = {
      roadmap: () => roadmap.call({}).then(carryOut),
      ticketsApp: () => ticketsApp.call({}).then(carryOut),
      restartDaemon: () => daemon.call({}).then((ok) => ok === true),
      quickSaveAll: () => saveAll.call({}).then((ok) => ok === true),
      allToChat: () => toChats.call({}).then((said) => (typeof said === "string" ? said : undefined)),
      quickLoadAll: () => loadAll.call({}).then((ok) => ok === true),
      vault: () => vault.call({}).then((ok) => ok === true),
      pick: (pick) =>
        (pick.call === "setDefault"
          ? setDefault({ provider: pick.provider })
          : setModel(pick.model === undefined ? { provider: pick.provider } : { provider: pick.provider, model: pick.model })
        ).then((ok) => ok === true),
      loadProviders,
      projectSettings: (tabId) => projectSettings({ tabId }),
      newCli: (params) => newCli(params).then((ok) => ok === true),
      root: workspaceRootOf(projects?.projects.filter((p) => !p.notCloned).map((p) => p.path) ?? []),
    };
    calls = own;
    return () => {
      if (calls === own) calls = undefined;
    };
  }, [roadmap, ticketsApp, daemon, saveAll, toChats, loadAll, vault, setDefault, setModel, loadProviders, projectSettings, newCli, projects]);
  return null;
}
