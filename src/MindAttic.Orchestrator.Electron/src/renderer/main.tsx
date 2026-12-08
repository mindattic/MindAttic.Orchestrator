import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "./theme/orchestrator.css";
import { createBridge } from "@mindattic/electron-react";
import { AppFrame, restoreTheme, ShellRoot } from "@mindattic/electron-shell";
import contract from "@mindattic/orchestrator-contract";
import { createRoot } from "react-dom/client";
import { app } from "./app/app";
import { routeDeepLinks } from "./app/deepLinks";
import { SidebarTree } from "./sidebar/SidebarTree";

// mountApp with AppFrame's sidebar slot: the shell's own mountApp renders a bare AppFrame.
const element = document.querySelector("#root");
if (!element) throw new Error('No element matches "#root".');
restoreTheme();
createRoot(element).render(
  <ShellRoot app={app} contract={contract} bridge={createBridge({ role: "electron" })} deepLinks={false}>
    <AppFrame sidebarFooter={<SidebarTree />} />
  </ShellRoot>,
);
routeDeepLinks(app.registry);
