import { toast } from "@mindattic/electron-react";
import { listenForDeepLinks, runCommand, type Registry } from "@mindattic/electron-shell";
import { parseDeepLink } from "../../shared/deeplink";
import { carryOut, type HostInstruction } from "./hostInstruction";
import { openRoute } from "./routes";

/**
 * Routes orchestrator:// links inside the app (M.ORCH-T3750): the one the app was started with and each a later start
 * hands over (Main's single instance passes its command line on). Pages open their route, commands run when the app
 * has them, ticket and open-file links are carried out as their host instruction (M.ORCH-T4032), and every other form is
 * refused with a notice. `openTicket` runs cmd.tickets.open.
 */
export function routeDeepLinks(registry: Registry, openTicket: (id: string) => Promise<HostInstruction>): () => void {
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
    switch (action.kind) {
      case "route":
        openRoute(action.route);
        return;
      case "command":
        if (!runCommand(registry, action.id)) toast({ kind: "warning", title: "Unknown command", message: action.id });
        return;
      case "ticket":
        void openTicket(action.id).then(carryOut, (error: unknown) => {
          toast({ kind: "warning", title: `Ticket ${action.id}`, message: error instanceof Error ? error.message : String(error) });
        });
        return;
      case "openFile":
        void carryOut({ kind: "openFile", target: action.path });
        return;
    }
  });
}
