import { prompt, toast } from "@mindattic/electron-react";
import { useEffect, useState } from "react";
import { openRoute } from "../app/routes";
import { chatIdsOn, liteProvider, newChatOn, newChatWaitMs } from "../dialogs/newCli";
import { host } from "../host";

/** The repo the last CliLite started in, offered again next time. */
const LAST_REPO_KEY = "orch.cliLiteRepo";

/** A CliLite Start opened, waited for: its login and the chats open on that login before Start. */
interface PendingLite {
  readonly login: string;
  readonly before: ReadonlySet<string>;
}

/**
 * A login's Open CliLite (M.ORCH-T5344, M.ORCH-T5490): asks for a repo or folder, opens a chat there on provider Lite (on a
 * member's login, Claude Code on that login's plan made lean; on the API key's, ChatHost's in-process Messages loop) through cmd.cli.new, then shows its chat page once the chats slice
 * lists it, or says it didn't show within newChatWaitMs. Given `repo` (a saved layout's restore, M.ORCH-T5353) it starts
 * there without asking and leaves the page where it is. Answers whether it started.
 */
export function useNewCliLite(): (login: string, repo?: string) => Promise<boolean> {
  const start = host.useHostCall("cmd.cli.new");
  const chats = host.useHostState("chats")?.chats;
  const [pending, setPending] = useState<PendingLite>();
  const opened = pending && chats ? newChatOn(chats, pending.login, pending.before) : undefined;

  useEffect(() => {
    if (!opened) return;
    openRoute({ kind: "cli", tabId: opened.chatId });
    setPending(undefined);
  }, [opened]);

  useEffect(() => {
    if (!pending) return;
    const timer = setTimeout(() => {
      toast({ kind: "warning", message: "The CliLite was started but didn't show up; ChatHost may still be opening it." });
      setPending(undefined);
    }, newChatWaitMs);
    return () => {
      clearTimeout(timer);
    };
  }, [pending]);

  return async (login: string, given?: string) => {
    const typed =
      given ??
      (await prompt({
        title: "Open CliLite",
        label: "Repo or folder",
        defaultValue: localStorage.getItem(LAST_REPO_KEY) ?? "",
        confirmLabel: "Start",
      }));
    const repo = typed?.trim();
    if (!repo) return false;
    if (given === undefined) localStorage.setItem(LAST_REPO_KEY, repo);
    const before = chatIdsOn(chats ?? [], login);
    let ok = false;
    try {
      ok = (await start.call({ login, repo, provider: liteProvider, kind: "chat" })) === true;
      if (!ok) toast({ kind: "warning", title: "CliLite not started", message: `${repo} didn't open as a CliLite; the log says why.` });
      else if (given === undefined) setPending({ login, before });
    } catch (error) {
      toast({ kind: "error", title: "CliLite not started", message: error instanceof Error ? error.message : String(error) });
    }
    return ok;
  };
}
