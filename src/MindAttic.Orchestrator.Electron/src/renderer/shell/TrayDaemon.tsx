import { useEffect } from "react";
import { host } from "../host";
import { orchestratorNative } from "../native";

/**
 * WPF's Tray.Refresh for Electron's tray (M.ORCH-T4288): hands Main the hostStats slice's daemonRunning each time it changes,
 * null until the slice has it, so the tray's dot, tooltip and Daemon line follow the daemon. Mounted once as a status item;
 * renders nothing.
 */
export function TrayDaemon() {
  const daemonRunning = host.useHostState("hostStats")?.daemonRunning ?? null;

  useEffect(() => {
    void orchestratorNative()
      ?.trayDaemon?.(daemonRunning)
      .catch(() => undefined);
  }, [daemonRunning]);

  return null;
}
