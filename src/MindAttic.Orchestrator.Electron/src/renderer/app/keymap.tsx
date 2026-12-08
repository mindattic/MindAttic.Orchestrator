import { currentLocation } from "@mindattic/electron-shell";
import { useEffect } from "react";
import { parseRoute, type OrchestratorRoute } from "../../shared/deeplink";
import { host } from "../host";
import { nextWaitingRoute, stepCliRoute, stepLoginRoute } from "../tabs/tabNav";
import type { TabsSlice } from "../tabs/tabStrip";
import { openRoute } from "./routes";

interface KeymapState {
  readonly tabs: TabsSlice | undefined;
  readonly waiting: readonly string[];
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

/** Gives the keyboard commands the slices they read; renders nothing (a status item, so it has the host). */
export function KeymapHost() {
  const tabs = host.useHostState("tabs");
  const waiting = host.useHostState("waiting");
  useEffect(() => {
    const own: KeymapState = { tabs, waiting: waiting?.keys ?? [] };
    state = own;
    return () => {
      if (state === own) state = undefined;
    };
  }, [tabs, waiting]);
  return null;
}
