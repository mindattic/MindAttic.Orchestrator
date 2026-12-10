/** Options for `mindattic-electron` (build, dev, release); everything left out is the kit's default. */

// M.ORCH-T4755: the macOS and Linux packages carry UiHost and ChatHost in their resources, staged for this machine's OS and CPU
// by scripts/stage-backends.mjs (ChatHost's executable is packaged only on its own OS and CPU), so each package is built for the
// CPU of the machine that builds it.
const backends = [
  { from: "../../artifacts/backends/${os}-${arch}/UiHost", to: "backend" },
  { from: "../../artifacts/backends/${os}-${arch}/ChatHost", to: "ChatHost" },
];
const thisCpu = process.arch === "arm64" ? "arm64" : "x64";

export default {
  appName: "MindAttic.Orchestrator",
  main: { bundle: [/^@mindattic\//] },
  builder: {
    appId: "com.mindattic.orchestrator.electron",
    // M.ORCH-T1888: the Orchestrator's vN, as version.ps1 counts it in the repo root. Windows PowerShell exists only on Windows;
    // macOS and Linux run it under PowerShell 7 (pwsh), which version.ps1 supports since M.ORCH-T3973 (M.ORCH-T4745).
    version: {
      command:
        process.platform === "win32"
          ? "powershell -NoProfile -ExecutionPolicy Bypass -File version.ps1"
          : "pwsh -NoProfile -File version.ps1",
    },
    config: {
      productName: "MindAttic Orchestrator",
      executableName: "MindAttic.Orchestrator.Electron",
      // The logo stamped with the Electron badge (tools/make-icons.ps1, M.ORCH-T4651); without it the exe shows Electron's default icon.
      win: { icon: "../../assets/icons/electron.ico" },
      // M.ORCH-T3940: orchestrator:// on macOS (CFBundleURLTypes) and Linux (x-scheme-handler/orchestrator in the .desktop).
      protocols: [{ name: "MindAttic Orchestrator", schemes: ["orchestrator"] }],
      // M.ORCH-T3959: with MINDATTIC_MAC_SIGN=1 the hook signs, notarises and staples the .app before the dmg and zip are packed (tools/mac-sign.ps1).
      afterSign: "./mac-after-sign.cjs",
      // npm run dist:mac on a Mac, once for each CPU on a Mac of that CPU; nothing here cross-builds macOS from Windows.
      mac: {
        target: [
          { target: "dmg", arch: [thisCpu] },
          { target: "zip", arch: [thisCpu] },
        ],
        extraResources: backends,
        category: "public.app-category.developer-tools",
        icon: "../../assets/icons/electron.icns",
      },
      // npm run dist:linux on Linux.
      linux: {
        target: [
          { target: "AppImage", arch: [thisCpu] },
          { target: "deb", arch: [thisCpu] },
        ],
        extraResources: backends,
        category: "Development",
        maintainer: "MindAttic",
        synopsis: "MindAttic Orchestrator",
        icon: "../../assets/icons/electron.png",
      },
    },
  },
};
