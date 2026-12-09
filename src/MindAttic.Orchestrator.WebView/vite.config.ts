import { webview2RendererPreset } from "@mindattic/webview2-shell/build";

// The pages are the Electron project's renderer, read in place as the Tauri entry reads them: every package they import
// resolves from this project, so the WPF shell and the MAUI app embed one bundle built on one kit.
export default webview2RendererPreset({
  rendererRoot: ".",
  outDir: "dist",
  port: 5175,
  config: {
    resolve: { dedupe: ["@mindattic/orchestrator-contract"] },
    server: { fs: { allow: [".."] } },
  },
});
