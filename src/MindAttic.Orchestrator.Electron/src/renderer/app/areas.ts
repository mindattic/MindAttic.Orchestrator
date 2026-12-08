import type { AreaContribution } from "@mindattic/electron-shell";
import type { AreaId } from "../../shared/deeplink";

/**
 * The top-level tabs (M.ORCH-T3869): Code is the dashboard (sidebar tree, login tabs, CLI pages, panels) and stays
 * mounted while another shows, so its terminals stay attached; Tickets and Flow open their own areas. Each route is
 * under its area's path, and the shown tab is this window's own, like the selected CLI.
 */
export const areaInfo: Readonly<Record<AreaId, Omit<AreaContribution, "id" | "sidebar">>> = {
  code: { title: "Code", accelerator: "CmdOrCtrl+1", keepAlive: true },
  tickets: { title: "Tickets", accelerator: "CmdOrCtrl+2" },
  flow: { title: "Flow", accelerator: "CmdOrCtrl+3" },
};

/** The command that switches to area `id` (the kit's Go to <area>). */
export const areaCommandId = (id: AreaId) => `shell.area.${id}`;
