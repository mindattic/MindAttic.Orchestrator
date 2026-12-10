import { BridgeError } from "@mindattic/electron-bridge";
import type { MethodHandler, NodeHost } from "@mindattic/electron-bridge/node";
import type { Logger } from "./log.js";

/** Who is calling (M.ORCH-T3914, docs/electron/remote-clients.md section 6): a local frontend or UiHost, or a paired remote client. */
export type CallerRole = "local" | "remote";

/**
 * The only methods a remote caller may call. An allow-list, not a deny-list: a method added to ChatHost is refused to a remote
 * caller until it is listed here. Left off on purpose: chat.create and chat.reopen (they start a session with a launch environment),
 * chat.searchFiles (it reads the machine's files), chat.rename, chat.close, chat.setMode, chat.setModel and chathost.drain.
 */
export const remoteAllowed: ReadonlySet<string> = new Set([
  "chat.list",
  "chat.subscribe",
  "chat.unsubscribe",
  "chat.history",
  "chat.send",
  "chat.permission.respond",
  "chat.respond",
  "chat.question.respond",
]);

/**
 * The role of each session, fixed when its connection is accepted: every session is local, as before, unless the path that accepts a
 * paired remote client's connection marks it remote. Every method mapped on the host this wraps checks the caller first, so a
 * remote caller gets 1006 Forbidden with `{ role, allowed }` for anything not on {@link remoteAllowed}, and one log line naming the
 * method and session, never its params.
 */
export class CallerRoles {
  readonly #remote = new Set<string>();

  constructor(private readonly log: Logger) {}

  markRemote(sessionId: string): void {
    this.#remote.add(sessionId);
  }

  forget(sessionId: string): void {
    this.#remote.delete(sessionId);
  }

  roleOf(sessionId: string): CallerRole {
    return this.#remote.has(sessionId) ? "remote" : "local";
  }

  require(method: string, sessionId: string): void {
    if (this.roleOf(sessionId) === "local" || remoteAllowed.has(method)) return;
    this.log.warn("Refused a method to a remote caller", { method, sessionId });
    throw new BridgeError(
      "forbidden",
      `${method} is not allowed for this caller.`,
      { data: { role: "remote", allowed: [...remoteAllowed] } },
    );
  }

  /** Makes every method mapped on `host` from now on check its caller's role before it runs. */
  guard(host: NodeHost): NodeHost {
    const map = host.mapMethod.bind(host);
    host.mapMethod = <P, R>(
      name: string,
      handler: MethodHandler<P, R>,
    ): void => {
      map<P, R>(name, (params, context) => {
        this.require(name, context.sessionId);
        return handler(params, context);
      });
    };
    return host;
  }
}
