import { useEffect, useState } from "react";
import { host } from "../host";
import { windowTitle } from "./cliMode";
import { ChatPage } from "./ChatPage";
import { CliTitleBar } from "./CliChrome";
import { chatClient } from "./useTranscript";

/**
 * A chat alone in its own window (M.ORCH-T5351), drawn as Claude Code in a terminal (M.ORCH-T5510): a draggable title bar
 * naming the repo over the chat in CLI mode, which has no chart (the sidebar shows usage). Its repo comes from ChatHost's own
 * chat list and its state from its own transcript (M.ORCH-T5526), so it never waits on the sidebar's chats slice; the slice's
 * entry is used when this window has one.
 */
export function SoloChat({ chatId }: { readonly chatId: string }) {
  const listed = host.useHostState("chats")?.chats.find((entry) => entry.chatId === chatId);
  const [own, setOwn] = useState<{ readonly cwd: string; readonly title: string } | null>(null);
  const [status, setStatus] = useState<string>("idle");
  useEffect(() => {
    let live = true;
    void chatClient(chatId)
      .list()
      .then((chats) => {
        const mine = chats.find((chat) => chat.chatId === chatId);
        if (live && mine) setOwn({ cwd: mine.cwd, title: mine.title });
      })
      .catch(() => undefined);
    return () => {
      live = false;
    };
  }, [chatId]);
  const cwd = listed?.cwd ?? own?.cwd;
  // The window's own title carries the state and the repo (M.ORCH-T5516); Main keeps the chat's marker after it.
  const title = cwd ? windowTitle(status, cwd) : "";
  useEffect(() => {
    if (title) document.title = title;
  }, [title]);
  return (
    <div className="orch-cli" style={{ height: "100vh", display: "flex", flexDirection: "column" }}>
      <CliTitleBar cwd={cwd} status={status} />
      <ChatPage chatId={chatId} title={listed?.title ?? own?.title ?? "CliLite"} cli cwd={cwd} onStatus={setStatus} />
    </div>
  );
}
