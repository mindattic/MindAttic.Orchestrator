import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "./theme/orchestrator.css";
import { createBridge } from "@mindattic/electron-react";
import { mountApp } from "@mindattic/electron-shell";
import contract from "@mindattic/orchestrator-contract";
import { app } from "./app/app";
import { routeDeepLinks } from "./app/deepLinks";
import { BadgedMenu } from "./notices/BadgedMenu";
import { beginSessionRestore, SessionRestore } from "./SessionRestore";
import { PhonePickers } from "./shell/PhoneLayout";

const bridge = createBridge({ role: "electron" });
// M.ORCH-T3752: the page this machine last showed comes back first; a start link, routed after it, wins.
beginSessionRestore();
mountApp(app, "#root", {
  contract,
  bridge,
  deepLinks: false,
  frame: {
    menu: <BadgedMenu />,
    actions: (
      <>
        <PhonePickers />
        <SessionRestore />
      </>
    ),
  },
});
routeDeepLinks(app.registry);
