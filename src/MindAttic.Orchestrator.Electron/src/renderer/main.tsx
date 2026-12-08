import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "./theme/orchestrator.css";
import { createBridge } from "@mindattic/electron-react";
import { defineApp, mountApp } from "@mindattic/electron-shell";
import contract from "@mindattic/orchestrator-contract";
import { HostInfoStatus } from "./HostInfoStatus";
import { HomePage } from "./pages/HomePage";
import { VariantsPage } from "./pages/VariantsPage";

const app = defineApp({
  name: "MindAttic Orchestrator",
  pages: [
    { id: "home", title: "Home", path: "/", component: HomePage },
    { id: "variants", title: "Variants", path: "/variants", component: VariantsPage },
  ],
  statusItems: [{ id: "host-info", align: "end", component: HostInfoStatus }],
});

mountApp(app, "#root", { contract, bridge: createBridge({ role: "electron" }) });
