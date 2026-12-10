import { toast } from "@mindattic/electron-react";
import { listenForDeepLinks, runCommand, type Registry } from "@mindattic/electron-shell";
import { parseDeepLink, type DeepLinkAction } from "../../shared/deeplink";
import { ticketRoute } from "../shared/ticketLinks";
import { carryOut } from "./hostInstruction";
import { openRoute } from "./routes";

/**
 * Routes orchestrator:// links inside the app (M.ORCH-T3750): the one the app was started with and each a later start
 * hands over (Main's single instance passes its command line on). Pages open their route, commands run when the app
 * has them, a ticket link opens the ticket in the Tickets tab (M.ORCH-T3923; WPF still hands it to Tickets Desktop), an
 * open-file link is carried out as its host instruction (M.ORCH-T4032), and every other form is refused with a notice.
 */
export function routeDeepLinks(registry: Registry): () => void {
  return listenForDeepLinks(({ path, query }) => {
    const action = parseDeepLink(path, query);
    if (!action) {
      toast({
        kind: "warning",
        title: "Unknown link",
        message: `orchestrator:/${path} isn't a link the Orchestrator opens.`,
      });
      return;
    }
    openDeepLink(registry, action);
  });
}

/** Carries out what an orchestrator:// link asks for, from Main's deep-link router or a link clicked in the app. */
export function openDeepLink(registry: Registry, action: DeepLinkAction): void {
  switch (action.kind) {
    case "route":
      openRoute(action.route);
      return;
    case "command":
      if (!runCommand(registry, action.id)) toast({ kind: "warning", title: "Unknown command", message: action.id });
      return;
    case "ticket":
      openRoute(ticketRoute(action.id));
      return;
    case "openFile":
      void carryOut({ kind: "openFile", target: action.path });
      return;
  }
}
