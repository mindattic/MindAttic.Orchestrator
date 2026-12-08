import { toast } from "@mindattic/electron-react";
import { listenForDeepLinks, runCommand, type Registry } from "@mindattic/electron-shell";
import { parseDeepLink } from "../../shared/deeplink";
import { openRoute } from "./routes";

/**
 * Routes orchestrator:// links inside the app (M.ORCH-T3750): the one the app was started with and each a later start
 * hands over (Main's single instance passes its command line on). Pages open their route, commands run when the app
 * has them, and every other form is refused with a notice.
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
    switch (action.kind) {
      case "route":
        openRoute(action.route);
        return;
      case "command":
        if (!runCommand(registry, action.id)) toast({ kind: "warning", title: "Unknown command", message: action.id });
        return;
      case "ticket":
      case "openFile":
        // M.ORCH-T4032: Electron carries out cmd.tickets.open's and openFile's host instructions.
        toast({
          kind: "info",
          title: action.kind === "ticket" ? `Ticket ${action.id}` : "Open file",
          message: `Opening ${action.kind === "ticket" ? "tickets" : "files"} from links isn't in the Electron app yet; the WPF dashboard opens it.`,
        });
        return;
    }
  });
}
