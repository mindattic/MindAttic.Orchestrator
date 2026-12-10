import { useEffect, useState } from "react";
import { createChatClient, type ChatClient } from "./client";
import { emptyTranscript, noteSent, reduceTranscript, type Transcript } from "./model/transcript";

let shared: ChatClient | undefined;

/** The renderer's one ChatClient, started on first use. */
export function chatClient(): ChatClient {
  if (!shared) {
    shared = createChatClient();
    void shared.start();
  }
  return shared;
}

/** A message this page sent, whose text the events name only by id. */
export interface SentMessage {
  readonly messageId: string;
  readonly text: string;
}

/** Which mount of each chat is the live one: a mount that has been replaced leaves the subscription to its successor. */
const mounts = new Map<string, object>();

/** `chatId`'s transcript, folded from its events from seq 1 on, with `sent`'s text on its card. */
export function useTranscript(chatId: string, sent?: SentMessage): { transcript: Transcript; error: string | null } {
  const [transcript, setTranscript] = useState(() =>
    sent ? noteSent(emptyTranscript, sent.messageId, sent.text) : emptyTranscript,
  );
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const mount = {};
    mounts.set(chatId, mount);
    const client = chatClient();
    client
      .subscribe(chatId, (event) => { setTranscript((t) => reduceTranscript(t, event)); }, 1)
      .catch((e: unknown) => {
        if (mounts.get(chatId) === mount) setError(e instanceof Error ? e.message : String(e));
      });
    return () => {
      if (mounts.get(chatId) !== mount) return;
      mounts.delete(chatId);
      void client.unsubscribe(chatId).catch(() => undefined);
    };
  }, [chatId]);

  return { transcript, error };
}
