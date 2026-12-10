/** Options for `mindattic-electron` (build, dev, release); everything left out is the kit's default. */
export default {
  appName: "MindAttic.Orchestrator",
  main: { bundle: [/^@mindattic\//] },
  builder: {
    appId: "com.mindattic.orchestrator.electron",
    // M.ORCH-T1888: the Orchestrator's vN, as version.ps1 counts it in the repo root.
    version: { command: "powershell -NoProfile -ExecutionPolicy Bypass -File version.ps1" },
    config: {
      productName: "MindAttic Orchestrator",
      executableName: "MindAttic.Orchestrator.Electron",
      // The logo stamped with the Electron badge (tools/make-icons.ps1, M.ORCH-T4651); without it the exe shows Electron's default icon.
      win: { icon: "../../assets/icons/electron.ico" },
    },
  },
};
