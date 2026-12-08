import type { OrchestratorRoute } from "../../shared/deeplink";
import type { LoginsSlice } from "../sidebar/loginCards";
import type { SidebarSlice } from "../sidebar/sidebarNodes";
import type { TicketTreeNode } from "./ticketNodes";

/** A worked leaf's mark (Core's TicketWorker): its login, its CLI's session and the node that runs it. */
export type TicketWorker = NonNullable<TicketTreeNode["working"]>;

/** What a worked leaf's badge shows: its CLI tab's title, its login's colour, its node's name, and where a click goes. */
export interface WorkingView {
  readonly title: string;
  readonly colour: string | null;
  readonly node: string | null;
  readonly login: string | null;
  /** cli/{session} when that CLI is a tab here; undefined when it runs elsewhere or isn't known. */
  readonly route: OrchestratorRoute | undefined;
}

/**
 * The badge of a worked leaf from its mark, the sidebar slice (which machine lists that session, and the tab's title) and
 * the logins slice (the login's colour). A session this machine lists opens its CLI; one another node lists is named
 * by that node and opens nothing here.
 */
export function workingView(
  worker: TicketWorker,
  sidebar: SidebarSlice | undefined,
  logins: LoginsSlice | undefined,
): WorkingView {
  const login = worker.login;
  const colour = login
    ? (logins?.logins.find((card) => card.email.toLowerCase() === login.toLowerCase())?.color ?? null)
    : null;
  const session = worker.session;
  const listed = session
    ? sidebar?.machines
        .flatMap((machine) => machine.logins.flatMap((l) => l.clis.map((cli) => ({ machine, cli }))))
        .find((entry) => entry.cli.tabId === session)
    : undefined;
  const nodeName =
    listed?.machine.name ?? sidebar?.machines.find((machine) => machine.nodeId === worker.node)?.name ?? worker.node;
  return {
    title: listed?.cli.title ?? "working",
    colour,
    node: nodeName,
    login,
    route: session && listed?.machine.isThis ? { kind: "cli", tabId: session } : undefined,
  };
}

/** The badge's tip: who works it, on which node and in which CLI, and what a click does. */
export function workingTip(view: WorkingView): string {
  const who = [view.login ? `by ${view.login}` : undefined, view.node ? `on ${view.node}` : undefined]
    .filter(Boolean)
    .join(" ");
  const where = view.route ? `; click to open ${view.title} in Code` : "";
  return `Being worked${who ? ` ${who}` : ""}${where}`;
}
