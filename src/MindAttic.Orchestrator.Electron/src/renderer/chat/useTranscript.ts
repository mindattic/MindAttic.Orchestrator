import { useCallback, useEffect, useState } from "react";
import type { ChatTranscriptEvent } from "../../shared/chat-contract";
import { createChatClient, type ChatClient } from "./client";
import { createFrameBatch } from "./frameBatch";
import { buildTranscript, emptyTranscript, noteSent, type Transcript } from "./model/transcript";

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

/**
 * `chatId`'s transcript, folded from its events from seq 1 on, with `sent`'s text on its card. Events are folded once per
 * animation frame (M.ORCH-T4695): the replay and each frame's streamed deltas are one pass and one state update.
 */
export function useTranscript(
  chatId: string,
  sent?: SentMessage,
): { transcript: Transcript; error: string | null; noteSent: (message: SentMessage) => void } {
  const [transcript, setTranscript] = useState(() =>
    sent ? noteSent(emptyTranscript, sent.messageId, sent.text) : emptyTranscript,
  );
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const mount = {};
    mounts.set(chatId, mount);
    const client = chatClient();
    const batch = createFrameBatch<ChatTranscriptEvent>((events) => {
      setTranscript((t) => buildTranscript(events, t));
    });
    client
      .subscribe(chatId, (event) => { batch.add(event); }, 1)
      .catch((e: unknown) => {
        if (mounts.get(chatId) === mount) setError(e instanceof Error ? e.message : String(e));
      });
    return () => {
      batch.cancel();
      if (mounts.get(chatId) !== mount) return;
      mounts.delete(chatId);
      void client.unsubscribe(chatId).catch(() => undefined);
    };
  }, [chatId]);

  const note = useCallback((message: SentMessage) => {
    setTranscript((t) => noteSent(t, message.messageId, message.text));
  }, []);

  return { transcript, error, noteSent: note };
}
