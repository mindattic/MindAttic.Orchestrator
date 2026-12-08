import { StatusBarItem } from "@mindattic/electron-react";
import { host } from "./host";
import { describeHostInfo } from "./hostInfo";

/** The status bar's host.info: UiHost's version and build, the machine as its tooltip. */
export function HostInfoStatus() {
  const info = host.useHostState("host.info");
  return info ? (
    <StatusBarItem tone="muted" title={info.machine} data-testid="host-info-status">
      {describeHostInfo(info)}
    </StatusBarItem>
  ) : null;
}
