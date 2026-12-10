import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "./theme/orchestrator.css";
import { createBridge, platform } from "@mindattic/electron-react";
import { mountOrchestrator } from "./mount";
import { electronNative } from "./native";

// Dev builds log renderer tasks over 50 ms (M.ORCH-T4694); packaged builds leave the module out.
if (import.meta.env.DEV) void import("./perf/longtasks").then(({ logLongTasks }) => logLongTasks());

// Electron's entry: the kit's ShellApi over the preload, the preload's native calls and the Bridge through Main.
const native = electronNative();
void mountOrchestrator({
  shell: platform(),
  ...(native && { native }),
  title: { platform: "Electron" },
  bridge: createBridge({ role: "electron" }),
});
