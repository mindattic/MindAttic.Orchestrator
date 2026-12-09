import type { OrchestratorNative } from "./OrchestratorNative";

declare global {
  interface Window {
    /** What Electron's preload exposes (src/preload/index.ts). */
    readonly orchestrator?: OrchestratorNative;
  }
}

/** Electron's native calls: each goes to the preload's window.orchestrator, and so to Main. Undefined outside Electron. */
export function electronNative(
  preload: OrchestratorNative | undefined = typeof window === "undefined" ? undefined : window.orchestrator,
): OrchestratorNative | undefined {
  if (!preload) return undefined;
  const { carryOut, windowHandle, captureWindow, openAdminShell, trayDaemon, appBuild } = preload;
  return {
    ...(carryOut && { carryOut: (instruction) => carryOut(instruction) }),
    ...(windowHandle && { windowHandle: () => windowHandle() }),
    ...(captureWindow && { captureWindow: () => captureWindow() }),
    ...(openAdminShell && { openAdminShell: (exe, root) => openAdminShell(exe, root) }),
    ...(trayDaemon && { trayDaemon: (daemonRunning) => trayDaemon(daemonRunning) }),
    ...(appBuild && { appBuild: () => appBuild() }),
  };
}
