import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "./theme/orchestrator.css";
import "./theme/settingsCog.css";
import { createBridge, platform } from "@mindattic/electron-react";
import { pickerParamsOf } from "../shared/arrangePicker";
import { mountOrchestrator } from "./mount";
import { electronNative } from "./native";
import { startTitleTips } from "./tooltips/titleTips";

// Every title tooltip as a rounded callout, at the setting's delay (M.ORCH-T5236), in every window this renderer draws.
startTitleTips();

// Dev builds log renderer tasks over 50 ms (M.ORCH-T4694); packaged builds leave the module out.
if (import.meta.env.DEV) void import("./perf/longtasks").then(({ logLongTasks }) => logLongTasks());

// M.ORCH-T5216: Main's Arrange picker window loads this page on the picker's route and shows the picker alone.
const picker = pickerParamsOf(location.hash) !== undefined;
if (picker) {
  void import("./sidebar/ArrangePicker").then(({ mountArrangePicker }) => {
    mountArrangePicker();
  });
} else {
  // Electron's entry: the kit's ShellApi over the preload, the preload's native calls and the Bridge through Main.
  const native = electronNative();
  void mountOrchestrator({
    shell: platform(),
    ...(native && { native }),
    title: { platform: "Electron" },
    bridge: createBridge({ role: "electron" }),
  });
}
