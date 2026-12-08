import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "./theme/orchestrator.css";
import { createBridge, platform } from "@mindattic/electron-react";
import { mountOrchestrator } from "./mount";
import { electronNative } from "./native";

// Electron's entry: the kit's ShellApi over the preload, the preload's native calls and the Bridge through Main.
const native = electronNative();
void mountOrchestrator({
  shell: platform(),
  ...(native && { native }),
  title: { platform: "Electron" },
  bridge: createBridge({ role: "electron" }),
});
