import { useEffect, useState } from "react";
import type { ChatInfo } from "../../shared/chat-contract";
import { chatClient } from "./useTranscript";

/** `chatId` as ChatHost (its own machine's, for a peer's chat) lists it, read once when the page opens; null until it answers. */
export function useChatInfo(chatId: string): ChatInfo | null {
  const [info, setInfo] = useState<ChatInfo | null>(null);

  useEffect(() => {
    let live = true;
    chatClient(chatId)
      .list()
      .then((chats) => {
        if (live) setInfo(chats.find((c) => c.chatId === chatId) ?? null);
      })
      .catch(() => undefined);
    return () => {
      live = false;
    };
  }, [chatId]);

  return info?.chatId === chatId ? info : null;
}
