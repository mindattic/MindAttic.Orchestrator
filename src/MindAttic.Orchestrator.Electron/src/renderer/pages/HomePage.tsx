import { EmptyState } from "@mindattic/electron-react";
import { host } from "../host";
import { describeHostInfo } from "../hostInfo";

export function HomePage() {
  const info = host.useHostState("host.info");
  return info ? (
    <EmptyState title={info.machine} description={describeHostInfo(info)} />
  ) : (
    <EmptyState title="MindAttic Orchestrator" description="Connecting to the backend..." />
  );
}
