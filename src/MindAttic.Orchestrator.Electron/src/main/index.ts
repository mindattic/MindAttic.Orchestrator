import { createApp } from "@mindattic/electron-main";

await createApp({
  name: "orchestrator",
  title: "MindAttic Orchestrator",
  protocol: "orchestrator",
  backend: {
    appName: "MindAttic.Orchestrator",
    devPath: "../MindAttic.Orchestrator.UiHost/bin/Debug/net10.0-windows/MindAttic.Orchestrator.UiHost.exe",
  },
});
