import type { AreaConfig } from "@mindattic/electron-shell";
import { routePatterns } from "../../shared/deeplink";
import { ChatPicker } from "../chat/ChatPicker";
import { CliPage } from "../pages/CliPage";
import { FlowPage } from "../pages/FlowPage";
import { HomePage } from "../pages/HomePage";
import { LoginPage } from "../pages/LoginPage";
import { PanelPage } from "../pages/PanelPage";
import { VariantsPage } from "../pages/VariantsPage";
import { withLoginTabs } from "../tabs/LoginTabs";
import { TicketsArea } from "../tickets/TicketsArea";

type AreaPages = NonNullable<AreaConfig["pages"]>;

/** The Code area's pages, under /code; login, cli and panel are routes (and orchestrator:// links), not sidebar entries. */
export const codePages: AreaPages = [
  { id: "home", title: "Home", path: "/", component: HomePage },
  { id: "login", title: "Login", path: routePatterns.login, sidebar: false, component: withLoginTabs(LoginPage) },
  { id: "cli", title: "CLI", path: routePatterns.cli, sidebar: false, component: withLoginTabs(CliPage) },
  { id: "panel", title: "Panel", path: routePatterns.panel, sidebar: false, component: PanelPage },
  { id: "variants", title: "Variants", path: "/variants", component: VariantsPage },
  { id: "chat", title: "Chat", path: "/chat", component: ChatPicker },
];

/** The Tickets area's pages, under /tickets. */
export const ticketsPages: AreaPages = [
  { id: "tickets", title: "Tickets", path: "/", component: TicketsArea },
  { id: "ticket", title: "Ticket", path: "/:id", sidebar: false, component: TicketsArea },
];

/** The Flow area's pages, under /flow. */
export const flowPages: AreaPages = [{ id: "flow", title: "Flow", path: "/", component: FlowPage }];
