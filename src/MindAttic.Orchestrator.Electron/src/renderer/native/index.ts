import { electronNative } from "./electronNative";
import { capabilitiesOf, type NativeCapabilities, type OrchestratorNative } from "./OrchestratorNative";

export { electronNative } from "./electronNative";
export { capabilitiesOf } from "./OrchestratorNative";
export type { HostInstruction, NativeCapabilities, OrchestratorNative } from "./OrchestratorNative";

let supplied: { readonly native: OrchestratorNative | undefined } | undefined;

/** Another shell supplies its own native calls before the app renders; undefined says the shell has none. */
export function setOrchestratorNative(native: OrchestratorNative | undefined): void {
  supplied = { native };
}

/** The shell's native calls: what setOrchestratorNative gave, Electron's otherwise. */
export const orchestratorNative = (): OrchestratorNative | undefined => (supplied ? supplied.native : electronNative());

export const nativeCapabilities = (): NativeCapabilities => capabilitiesOf(orchestratorNative());
