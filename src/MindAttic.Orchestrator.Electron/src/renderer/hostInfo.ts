import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** UiHost's `host.info` state, typed by the Orchestrator contract. */
export type HostInfo = StateOf<typeof contract, "host.info">;

/** "v884 · Release · node 1a2b" (the node part only when this machine is enrolled in a mesh). */
export function describeHostInfo(info: HostInfo): string {
  return [info.appVersion, info.build, ...(info.nodeId ? [`node ${info.nodeId}`] : [])].join(" · ");
}
