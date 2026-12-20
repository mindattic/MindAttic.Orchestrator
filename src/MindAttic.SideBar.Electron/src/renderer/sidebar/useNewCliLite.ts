import { toast } from "@mindattic/electron-react";
import { liteProvider } from "../dialogs/newCli";
import { host } from "../host";

/**
 * Starts a CliLite (M.ORCH-T5344, M.ORCH-T5490) on `login` in `repo` without asking, for a saved layout's restore
 * (M.ORCH-T5353): a chat on provider Lite (on a member's login, Claude Code on that login's plan made lean; on the API key's,
 * ChatHost's in-process Messages loop) through cmd.cli.new, leaving the page where it is. The sidebar's Open CliLite picks its
 * repos in the New CLI dialog (openCliLiteDialog, M.ORCH-T5497). Answers whether it started.
 */
export function useNewCliLite(): (login: string, repo: string) => Promise<boolean> {
  const start = host.useHostCall("cmd.cli.new");

  return async (login: string, repo: string) => {
    const folder = repo.trim();
    if (!folder) return false;
    let ok = false;
    try {
      ok = (await start.call({ login, repo: folder, provider: liteProvider, kind: "chat" })) === true;
      if (!ok) toast({ kind: "warning", title: "CliLite not started", message: `${repo} didn't open as a CliLite; the log says why.` });
    } catch (error) {
      toast({ kind: "error", title: "CliLite not started", message: error instanceof Error ? error.message : String(error) });
    }
    return ok;
  };
}
