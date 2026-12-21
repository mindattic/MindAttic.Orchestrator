import { createContext, useContext } from "react";

/** Whether the chat is drawn in Claude-CLI mode (M.ORCH-T5510); ChatPage provides it, the transcript's parts read it. */
export const CliModeContext = createContext(false);

/** True inside a chat drawn in Claude-CLI mode. */
export const useCliMode = (): boolean => useContext(CliModeContext);
