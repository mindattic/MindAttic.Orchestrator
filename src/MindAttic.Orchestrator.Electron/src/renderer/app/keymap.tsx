import { platform, prompt, toast } from "@mindattic/electron-react";
import { currentLocation } from "@mindattic/electron-shell";
import { useEffect } from "react";
import { parseRoute, type OrchestratorRoute } from "../../shared/deeplink";
import { host } from "../host";
import { steppedZoom } from "../shell/zoom";
import { nextWaitingRoute, stepCliRoute, stepLoginRoute } from "../tabs/tabNav";
import { broadcastPaused, loginOfTab, pauseCall, renameCall, type BroadcastSlice, type TabsSlice } from "../tabs/tabStrip";
import { openRoute } from "./routes";

interface KeymapState {
  readonly tabs: TabsSlice | undefined;
  readonly waiting: readonly string[];
  readonly broadcast: BroadcastSlice | undefined;
  readonly rename: (params: { tabId: string; title: string }) => Promise<unknown>;
  readonly pause: (params: ReturnType<typeof pauseCall>) => Promise<unknown>;
  readonly quicksave: (params: { sessionId: string }) => Promise<unknown>;
}

let state: KeymapState | undefined;

const shownRoute = (): OrchestratorRoute | undefined => parseRoute(currentLocation().path);

const open = (route: OrchestratorRoute | undefined): void => {
  if (route) openRoute(route);
};

/** Ctrl+Tab (+1) and Ctrl+Shift+Tab (-1): the next or previous login's page. */
export const stepLogin = (by: 1 | -1): void => {
  open(stepLoginRoute(state?.tabs, shownRoute(), by));
};

/** Ctrl+Right (+1) and Ctrl+Left (-1): the next or previous CLI of the shown login's. */
export const stepCli = (by: 1 | -1): void => {
  open(stepCliRoute(state?.tabs, shownRoute(), by));
};

/** Ctrl+J: the next CLI waiting on you, longest wait first. */
export const jumpToWaiting = (): void => {
  open(nextWaitingRoute(state?.waiting ?? [], shownRoute()));
};

/** The tab of the CLI whose page is on screen, or undefined when none is. */
export const shownTabId = (): string | undefined => {
  const route = shownRoute();
  return route?.kind === "cli" ? route.tabId : undefined;
};

/** Whether a CLI's page is on screen: when F2 and Ctrl+Shift+B apply. */
export const cliShown = (): boolean => shownTabId() !== undefined;

/** F2: the Rename tab dialog on the shown CLI, as WPF's OnRenameKey. */
export const renameShownCli = async (): Promise<void> => {
  const tabId = shownTabId();
  if (tabId) await renameCli(tabId);
};

/** The Rename tab dialog on CLI tab <tabId>: F2 on the shown one, and the tab menu's Rename... (M.ORCH-T4870). */
export const renameCli = async (tabId: string): Promise<void> => {
  const tab = tabId ? loginOfTab(state?.tabs, tabId)?.tabs.find((item) => item.id === tabId) : undefined;
  if (!tab) return;
  const typed = await prompt({ title: "Rename tab", label: "Name", defaultValue: tab.title, confirmLabel: "Rename" });
  const params = renameCall(tab, typed);
  if (!params) return;
  const done = await state?.rename(params);
  if (done === undefined) toast({ kind: "error", message: `Couldn't rename ${tab.title}.` });
};

/** Ctrl+Shift+B: pauses or resumes what remote viewers see of the shown CLI, as WPF's OnBroadcastKey. */
export const toggleBroadcast = async (): Promise<void> => {
  const tabId = shownTabId();
  if (!tabId) return;
  const done = await state?.pause(pauseCall(tabId, !broadcastPaused(state.broadcast, tabId)));
  if (done === undefined) toast({ kind: "error", message: "Couldn't change the broadcast." });
};

/** Dashboard > Quicksave shown CLI: Core saves the shown CLI's handoff and says how it went in a shared notification. */
export const quicksaveShownCli = async (): Promise<void> => {
  const sessionId = shownTabId();
  if (!sessionId) return;
  const done = await state?.quicksave({ sessionId });
  if (done === undefined) toast({ kind: "error", message: "Couldn't quicksave the shown CLI." });
};

/** Whether the shell can zoom this window (the ShellApi's zoom capability): when the zoom keys apply. */
export const zoomAvailable = (): boolean => platform().capabilities.zoom;

/** Ctrl+= (+1) and Ctrl+- (-1): this window's zoom one step in or out, within WPF's bounds; Main saves it per window. */
export const zoomBy = async (by: 1 | -1): Promise<void> => {
  const zoom = platform().zoom;
  if (zoom) await zoom.set(steppedZoom(await zoom.get(), by));
};

/** Ctrl+0: this window back at 100%. */
export const resetZoom = async (): Promise<void> => {
  await platform().zoom?.set(1);
};

/** Gives the keyboard commands the slices and host calls they use; renders nothing (a status item, so it has the host). */
export function KeymapHost() {
  const tabs = host.useHostState("tabs");
  const waiting = host.useHostState("waiting");
  const broadcast = host.useHostState("broadcast");
  const rename = host.useHostCall("cmd.tab.rename");
  const pause = host.useHostCall("cmd.broadcast.pause");
  const quicksave = host.useHostCall("cmd.sessions.quicksaveShown");
  useEffect(() => {
    const own: KeymapState = {
      tabs,
      waiting: waiting?.keys ?? [],
      broadcast,
      rename: (params) => rename.call(params),
      pause: (params) => pause.call(params),
      quicksave: (params) => quicksave.call(params),
    };
    state = own;
    return () => {
      if (state === own) state = undefined;
    };
  }, [tabs, waiting, broadcast, rename, pause, quicksave]);
  return null;
}
