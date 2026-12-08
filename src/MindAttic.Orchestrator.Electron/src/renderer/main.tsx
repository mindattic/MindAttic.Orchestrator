import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import { createBridge } from "@mindattic/electron-react";
import { defineApp, mountApp } from "@mindattic/electron-shell";
import contract from "../../contract";
import { HomePage } from "./pages/HomePage";

const app = defineApp({
  name: "MindAttic Orchestrator",
  pages: [{ id: "home", title: "Home", path: "/", component: HomePage }],
});

mountApp(app, "#root", { contract, bridge: createBridge({ role: "electron" }) });
