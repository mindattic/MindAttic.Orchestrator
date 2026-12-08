import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "./theme/orchestrator.css";
import { createBridge } from "@mindattic/electron-react";
import { mountApp } from "@mindattic/electron-shell";
import contract from "@mindattic/orchestrator-contract";
import { app } from "./app/app";
import { routeDeepLinks } from "./app/deepLinks";
import { PhonePickers } from "./shell/PhoneLayout";

const bridge = createBridge({ role: "electron" });
mountApp(app, "#root", { contract, bridge, deepLinks: false, frame: { actions: <PhonePickers /> } });
routeDeepLinks(app.registry, (id) => bridge.connection.call("cmd.tickets.open", { id }));
