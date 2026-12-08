import { useEffect } from "react";
import { host } from "./host";
import { windowTitle, windowTitleShell } from "./hostInfo";

/** Keeps the window's title on UiHost's version and the shell's name (M.ORCH-T4299); renders nothing. */
export function WindowTitle() {
  const info = host.useHostState("host.info");
  const appVersion = info?.appVersion;
  useEffect(() => {
    const shell = windowTitleShell();
    if (!shell) return;
    const title = windowTitle(appVersion === undefined ? undefined : { appVersion }, shell.platform);
    if (shell.apply) shell.apply(title);
    else document.title = title;
  }, [appVersion]);
  return null;
}
