import { useCallback, useEffect, useRef, useState } from "react";
import type { ChatTranscriptEvent } from "../../shared/chat-contract";
import { createChatClient, type ChatClient } from "./client";
import { createFrameBatch } from "./frameBatch";
import {
  HISTORY_PAGE_SIZE,
  openingCursor,
  prependPage,
  rebuildTranscript,
  type HistoryCursor,
} from "./model/paging";
import { buildTranscript, emptyTranscript, noteSent, type Transcript } from "./model/transcript";
import { peerChatClient } from "./peerChat";

let shared: ChatClient | undefined;

/** The ChatClient of `chatId`: its peer relay's when the page opened it as a peer's chat (M.ORCH-T4785), else the renderer's one, started on first use. */
export function chatClient(chatId?: string): ChatClient {
  const peer = chatId === undefined ? undefined : peerChatClient(chatId);
  if (peer) return peer;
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
 * `chatId`'s transcript, with `sent`'s text on its card. It opens on the newest `chat.history` page and is subscribed from
 * that page's first seq; `loadOlder` puts the page before in front and folds the retained events again (M.ORCH-T4694).
 * Events are folded once per animation frame (M.ORCH-T4695): the replay and each frame's streamed deltas are one pass
 * and one state update.
 */
export function useTranscript(
  chatId: string,
  sent?: SentMessage,
): {
  transcript: Transcript;
  error: string | null;
  noteSent: (message: SentMessage) => void;
  hasOlder: boolean;
  loadOlder: () => void;
} {
  const [transcript, setTranscript] = useState(() =>
    sent ? noteSent(emptyTranscript, sent.messageId, sent.text) : emptyTranscript,
  );
  const [error, setError] = useState<string | null>(null);
  const [hasOlder, setHasOlder] = useState(false);
  const loadOlderRef = useRef<() => void>(() => undefined);

  useEffect(() => {
    const mount = {};
    mounts.set(chatId, mount);
    const live = () => mounts.get(chatId) === mount;
    const client = chatClient(chatId);
    let retained: ChatTranscriptEvent[] = [];
    let cursor: HistoryCursor | null = null;
    let loading = false;
    const fail = (e: unknown) => {
      if (live()) setError(e instanceof Error ? e.message : String(e));
    };
    const batch = createFrameBatch<ChatTranscriptEvent>((events) => {
      retained = retained.concat(events);
      setTranscript((t) => buildTranscript(events, t));
    });
    const open = async () => {
      const newest = await client.history({ chatId, limit: HISTORY_PAGE_SIZE }).catch(() => null);
      if (!live()) return;
      const opening = newest ? openingCursor(newest) : { beforeSeq: 1, hasMore: false };
      await client.subscribe(chatId, (event) => { batch.add(event); }, opening.beforeSeq);
      if (!live()) return;
      cursor = opening;
      setHasOlder(opening.hasMore);
    };
    loadOlderRef.current = () => {
      const from = cursor;
      if (!from?.hasMore || loading) return;
      loading = true;
      client
        .history({ chatId, beforeSeq: from.beforeSeq, limit: HISTORY_PAGE_SIZE })
        .then((page) => {
          if (!live() || cursor !== from) return;
          const next = prependPage(retained, from, page);
          retained = next.events;
          cursor = next.cursor;
          const events = retained;
          setTranscript((t) => rebuildTranscript(events, t));
          setHasOlder(next.cursor.hasMore);
        }, fail)
        .finally(() => {
          loading = false;
        });
    };
    open().catch(fail);
    return () => {
      batch.cancel();
      loadOlderRef.current = () => undefined;
      if (!live()) return;
      mounts.delete(chatId);
      void client.unsubscribe(chatId).catch(() => undefined);
    };
  }, [chatId]);

  const note = useCallback((message: SentMessage) => {
    setTranscript((t) => noteSent(t, message.messageId, message.text));
  }, []);
  const loadOlder = useCallback(() => {
    loadOlderRef.current();
  }, []);

  return { transcript, error, noteSent: note, hasOlder, loadOlder };
}
