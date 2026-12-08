import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "./theme/orchestrator.css";
import { createBridge } from "@mindattic/electron-react";
import { mountApp } from "@mindattic/electron-shell";
import contract from "@mindattic/orchestrator-contract";
import { app } from "./app/app";
import { routeDeepLinks } from "./app/deepLinks";

mountApp(app, "#root", { contract, bridge: createBridge({ role: "electron" }), deepLinks: false });
routeDeepLinks(app.registry);
