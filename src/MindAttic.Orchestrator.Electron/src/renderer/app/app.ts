import { defineApp } from "@mindattic/electron-shell";
import { CodeSidebar } from "../sidebar/CodeSidebar";
import { areaInfo } from "./areas";
import { aboutInfo } from "./mainMenu";
import { commands, menus } from "./menus";
import { codePages, flowPages, ticketsPages } from "./pages";
import { pacingSettings } from "../pacing/PacingPanel";
import { queueCommands } from "../prompts/queueCommands";
import { selfManageSettings } from "../selfmanage/GuardPanel";
import { dashboardSettings } from "./preferences";
import { statusItems } from "./statusItems";

/** The Orchestrator frame: the kit shell with the Code, Tickets and Flow areas, the dashboard's menus and status items. */
export const app = defineApp({
  name: "MindAttic Orchestrator",
  areas: [
    { id: "code", ...areaInfo.code, sidebar: CodeSidebar, pages: codePages },
    { id: "tickets", ...areaInfo.tickets, sidebar: false, pages: ticketsPages },
    { id: "flow", ...areaInfo.flow, sidebar: false, pages: flowPages },
  ],
  commands: [...commands, ...queueCommands],
  menus,
  statusItems,
  settings: [dashboardSettings, pacingSettings, selfManageSettings],
  about: aboutInfo,
});
