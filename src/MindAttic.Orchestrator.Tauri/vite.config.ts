import { rendererPreset } from "@mindattic/electron-build/vite";

// Build configuration only, until the Tauri kit ships a preset (M.COMP-T502). The pages are the Electron project's
// renderer, read in place: every package they import resolves from this project, so the two entries share one kit.
export default rendererPreset({
  rendererRoot: ".",
  outDir: "dist",
  port: 5174,
  // The webviews Tauri 2 runs in: WebView2 on Windows, WKWebView elsewhere.
  target: process.env.TAURI_ENV_PLATFORM === "windows" || process.platform === "win32" ? "chrome105" : "safari15",
  config: {
    resolve: {
      dedupe: [
        "react",
        "react-dom",
        "@mindattic/electron-bridge",
        "@mindattic/electron-react",
        "@mindattic/electron-shell",
        "@mindattic/electron-tokens",
        "@mindattic/orchestrator-contract",
      ],
    },
    server: { fs: { allow: [".."] }, watch: { ignored: ["**/src-tauri/**"] } },
  },
});
