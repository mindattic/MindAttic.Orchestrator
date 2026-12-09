import { tauriRendererPreset } from "@mindattic/tauri-shell/build";

// The pages are the Electron project's renderer, read in place: every package they import resolves from this project,
// so the two entries share one kit.
export default tauriRendererPreset({
  rendererRoot: ".",
  outDir: "dist",
  port: 5174,
  config: {
    resolve: { dedupe: ["@mindattic/orchestrator-contract"] },
    server: { fs: { allow: [".."] } },
  },
});
