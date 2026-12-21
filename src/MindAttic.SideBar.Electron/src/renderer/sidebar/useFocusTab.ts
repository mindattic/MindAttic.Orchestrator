import { useCallback } from "react";
import { host } from "../host";
import { withPins } from "./cliPrefs";

/** Brings tab `tabId`'s own window forward (cmd.cli.focus); resolves to cmd.cli.focus's answer. */
export function useFocusTab(): (tabId: string) => Promise<unknown> {
  const focusWindow = host.useHostCall("cmd.cli.focus");
  return useCallback((tabId: string) => focusWindow.call(withPins({ tabId })), [focusWindow]);
}
