import type { AreaContribution } from "@mindattic/electron-shell";
import { createElement } from "react";
import type { AreaId } from "../../shared/deeplink";
import { FlowAreaBadge, TicketsAreaBadge } from "../shell/AreaBadges";

/**
 * The top-level tabs (M.ORCH-T3869): Code is the dashboard (sidebar tree, login tabs, CLI pages, panels) and stays
 * mounted while another shows, so its terminals stay attached; Tickets and Flow open their own areas. Each route is
 * under its area's path, and the shown tab is this window's own, like the selected CLI. Tickets and Flow carry their
 * badges (M.ORCH-T3980) in the tab's badge slot, which screen readers announce (M.COMP-T663): the approvals waiting
 * and the worst Flow health.
 */
export const areaInfo: Readonly<Record<AreaId, Omit<AreaContribution, "id" | "sidebar">>> = {
  code: { title: "Code", accelerator: "CmdOrCtrl+1", keepAlive: true },
  tickets: { title: "Tickets", accelerator: "CmdOrCtrl+2", badge: createElement(TicketsAreaBadge) },
  flow: { title: "Flow", accelerator: "CmdOrCtrl+3", badge: createElement(FlowAreaBadge) },
};

/** The command that switches to area `id` (the kit's Go to <area>). */
export const areaCommandId = (id: AreaId) => `shell.area.${id}`;
