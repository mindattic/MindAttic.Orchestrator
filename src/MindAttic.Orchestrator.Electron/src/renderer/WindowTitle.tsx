import { useEffect, useState } from "react";
import { host } from "./host";
import { windowTitle, windowTitleShell } from "./hostInfo";
import { orchestratorNative } from "./native";

/**
 * The title bar's text, which the window's title follows (M.ORCH-T4299, M.ORCH-T4611): "MindAttic Orchestrator v884
 * (Electron)", the vN this app's own build reports, else UiHost's when the build has none (unpackaged, or a shell
 * without appBuild).
 */
export function WindowTitle() {
  const info = host.useHostState("host.info");
  const [ownVersion, setOwnVersion] = useState<string>();
  useEffect(() => {
    void orchestratorNative()
      ?.appBuild?.()
      .then((build) => {
        setOwnVersion(build.version);
      });
  }, []);
  const shell = windowTitleShell();
  const appVersion = ownVersion ?? info?.appVersion;
  const title = shell
    ? windowTitle(appVersion === undefined ? undefined : { appVersion }, shell.platform)
    : "MindAttic Orchestrator";
  useEffect(() => {
    if (!shell) return;
    if (shell.apply) shell.apply(title);
    else document.title = title;
  }, [shell, title]);
  return <>{title}</>;
}
