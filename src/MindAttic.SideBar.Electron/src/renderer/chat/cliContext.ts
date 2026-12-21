import { createContext, useContext } from "react";

/** Whether the chat is drawn in Claude-CLI mode (M.ORCH-T5510); ChatPage provides it, the transcript's parts read it. */
export const CliModeContext = createContext(false);

/** True inside a chat drawn in Claude-CLI mode. */
export const useCliMode = (): boolean => useContext(CliModeContext);

/** Ctrl+O's verbose mode (M.ORCH-T5521): every tool's whole output, unfolded; `toggle` flips it. */
export interface CliVerbose {
  readonly verbose: boolean;
  readonly toggle: () => void;
}

export const CliVerboseContext = createContext<CliVerbose>({ verbose: false, toggle: () => undefined });

/** The chat's verbose mode, and the way to flip it. */
export const useCliVerbose = (): CliVerbose => useContext(CliVerboseContext);
