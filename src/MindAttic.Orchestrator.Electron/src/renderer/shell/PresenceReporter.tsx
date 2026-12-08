import { useEffect, useRef } from "react";
import { host } from "../host";
import type { TabsSlice } from "../notices/toastBridge";
import { PRESENCE_REPORT_MS, presenceReport, type PresenceReport } from "./presence";

/** When the person last pressed a key or clicked in this window. */
let lastInputMs = Date.now();

interface Latest {
  readonly tabs: TabsSlice | undefined;
  readonly report: { readonly call: (params: PresenceReport) => Promise<unknown> };
}

const send = ({ tabs, report }: Latest) => {
  void report.call(presenceReport(window.location.hash, tabs, lastInputMs)).catch(() => undefined);
};

/**
 * WPF's presence publishing (MainViewModel.PublishPresence) for Electron (M.ORCH-T4057): reports the CLI tab on screen, every
 * tab open and the person's last key or click through cmd.presence.report when the route or the tabs change and every
 * PRESENCE_REPORT_MS, so the other nodes see which CLI this window shows and the row clears once the person is idle. Mounted
 * once as a status item; renders nothing.
 */
export function PresenceReporter() {
  const tabs = host.useHostState("tabs");
  const report = host.useHostCall("cmd.presence.report");
  const latest = useRef<Latest>({ tabs, report });

  useEffect(() => {
    latest.current = { tabs, report };
    send(latest.current);
  }, [tabs, report]);

  useEffect(() => {
    const onInput = () => { lastInputMs = Date.now(); };
    const onRoute = () => { send(latest.current); };
    window.addEventListener("keydown", onInput, true);
    window.addEventListener("pointerdown", onInput, true);
    window.addEventListener("hashchange", onRoute);
    const timer = window.setInterval(onRoute, PRESENCE_REPORT_MS);
    return () => {
      window.removeEventListener("keydown", onInput, true);
      window.removeEventListener("pointerdown", onInput, true);
      window.removeEventListener("hashchange", onRoute);
      window.clearInterval(timer);
    };
  }, []);

  return null;
}
