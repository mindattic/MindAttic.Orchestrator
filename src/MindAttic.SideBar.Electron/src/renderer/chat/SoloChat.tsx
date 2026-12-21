import { useEffect } from "react";
import { host } from "../host";
import { windowTitle } from "./cliMode";
import { ChatPage } from "./ChatPage";
import { CliTitleBar } from "./CliChrome";

/** A chat alone in its own window (M.ORCH-T5351), drawn as Claude Code in a terminal (M.ORCH-T5510): a draggable title bar
 * naming the repo over the chat in CLI mode, which has no chart (the sidebar shows usage). */
export function SoloChat({ chatId }: { readonly chatId: string }) {
  const chat = host.useHostState("chats")?.chats.find((entry) => entry.chatId === chatId);
  // The window's own title carries the state and the repo (M.ORCH-T5516); Main keeps the chat's marker after it.
  const title = chat ? windowTitle(chat.status, chat.cwd) : "";
  useEffect(() => {
    if (title) document.title = title;
  }, [title]);
  return (
    <div className="orch-cli" style={{ height: "100vh", display: "flex", flexDirection: "column" }}>
      <CliTitleBar cwd={chat?.cwd} status={chat?.status} />
      <ChatPage chatId={chatId} title={chat?.title ?? "CliLite"} cli cwd={chat?.cwd} />
    </div>
  );
}
