import { defineApp } from "@mindattic/electron-shell";
import { commands, menus } from "./menus";
import { pages } from "./pages";
import { statusItems } from "./statusItems";

/** The Orchestrator frame: the kit shell with the dashboard's pages, menus and status items. */
export const app = defineApp({ name: "MindAttic Orchestrator", pages, commands, menus, statusItems });
