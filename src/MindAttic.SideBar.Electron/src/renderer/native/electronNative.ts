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
  const {
    carryOut,
    windowHandle,
    captureWindow,
    openAdminShell,
    trayDaemon,
    trayWaiting,
    appBuild,
    exitApp,
    terminalSchemes,
    dockLeft,
    slideSettings,
    setSlideSettings,
    openArrangePicker,
    warmArrangePicker,
    releaseArrangePicker,
    closeArrangePicker,
    onArrangePicked,
    resizeArrangePicker,
    arrangePickerDone,
    onArrangePickerInput,
    arrangePickerReady,
    onArrangePickerSession,
  } = preload;
  return {
    ...(carryOut && { carryOut: (instruction) => carryOut(instruction) }),
    ...(windowHandle && { windowHandle: () => windowHandle() }),
    ...(captureWindow && { captureWindow: () => captureWindow() }),
    ...(openAdminShell && { openAdminShell: (exe, root) => openAdminShell(exe, root) }),
    ...(trayDaemon && { trayDaemon: (daemonRunning) => trayDaemon(daemonRunning) }),
    ...(trayWaiting && { trayWaiting: (count) => trayWaiting(count) }),
    ...(appBuild && { appBuild: () => appBuild() }),
    ...(exitApp && { exitApp: () => exitApp() }),
    ...(terminalSchemes && { terminalSchemes: () => terminalSchemes() }),
    ...(dockLeft && { dockLeft: () => dockLeft() }),
    ...(slideSettings && { slideSettings: () => slideSettings() }),
    ...(setSlideSettings && { setSlideSettings: (change) => setSlideSettings(change) }),
    ...(openArrangePicker && { openArrangePicker: (open) => openArrangePicker(open) }),
    ...(warmArrangePicker && { warmArrangePicker: () => warmArrangePicker() }),
    ...(releaseArrangePicker && { releaseArrangePicker: () => releaseArrangePicker() }),
    ...(closeArrangePicker && { closeArrangePicker: () => closeArrangePicker() }),
    ...(onArrangePicked && { onArrangePicked: (listener) => onArrangePicked(listener) }),
    ...(resizeArrangePicker && { resizeArrangePicker: (session, size) => resizeArrangePicker(session, size) }),
    ...(arrangePickerDone && { arrangePickerDone: (session, size) => arrangePickerDone(session, size) }),
    ...(onArrangePickerInput && { onArrangePickerInput: (listener) => onArrangePickerInput(listener) }),
    ...(arrangePickerReady && { arrangePickerReady: () => arrangePickerReady() }),
    ...(onArrangePickerSession && { onArrangePickerSession: (listener) => onArrangePickerSession(listener) }),
  };
}
