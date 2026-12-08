import type { PageContribution } from "@mindattic/electron-shell";
import { routePatterns } from "../../shared/deeplink";
import { CliPage } from "../pages/CliPage";
import { HomePage } from "../pages/HomePage";
import { LoginPage } from "../pages/LoginPage";
import { PanelPage } from "../pages/PanelPage";
import { VariantsPage } from "../pages/VariantsPage";
import { withLoginTabs } from "../tabs/LoginTabs";

/** The Orchestrator's pages; login, cli and panel are routes (and orchestrator:// links), not sidebar entries. */
export const pages: readonly PageContribution[] = [
  { id: "home", title: "Home", path: "/", component: HomePage },
  { id: "login", title: "Login", path: routePatterns.login, sidebar: false, component: withLoginTabs(LoginPage) },
  { id: "cli", title: "CLI", path: routePatterns.cli, sidebar: false, component: withLoginTabs(CliPage) },
  { id: "panel", title: "Panel", path: routePatterns.panel, sidebar: false, component: PanelPage },
  { id: "variants", title: "Variants", path: "/variants", component: VariantsPage },
];
