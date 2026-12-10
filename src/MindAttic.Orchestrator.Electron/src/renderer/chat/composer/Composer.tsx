import { Button, TextArea } from "@mindattic/electron-react";
import { useRef, useState, useSyncExternalStore, type KeyboardEvent } from "react";
import type { Transcript } from "../model/transcript";
import { chatClient, type SentMessage } from "../useTranscript";
import { FooterBar } from "./FooterBar";
import { nextMode } from "./footer";
import { canSend, composerDisabledReason, composerKeyAction, getDraft, lastMessage, setDraft } from "./keys";
import { changeMode } from "./ModePicker";
import { QueueChips } from "./QueueChips";

export interface ComposerProps {
  readonly chatId: string;
  readonly transcript: Transcript;
  /** Called with each message ChatHost took, so its card shows the text. */
  readonly onSent: (message: SentMessage) => void;
}

/**
 * The chat's composer (M.ORCH-T3673): Enter sends, Shift+Enter adds a line, Esc (or Stop) interrupts the running turn,
 * Up in an empty box recalls the last message, Shift+Tab steps the permission mode (M.ORCH-T3676). A message sent while
 * Claude works waits as a queued chip until the turn ends. The draft is kept per chat for the session (mount it keyed by
 * chat); the box grows to 40% of the page. The footer bar under it holds the pickers and the cost.
 */
export function Composer({ chatId, transcript, onSent }: ComposerProps) {
  const client = chatClient();
  const status = useSyncExternalStore(client.connection.status.subscribe, client.connection.status.getSnapshot);
  const disabledReason = composerDisabledReason(status.state);
  const [draft, setDraftState] = useState(() => getDraft(chatId));
  const [error, setError] = useState<string | null>(null);
  const input = useRef<HTMLTextAreaElement>(null);
  const running = transcript.streaming;

  const change = (text: string) => {
    setDraftState(text);
    setDraft(chatId, text);
  };

  const send = () => {
    if (!canSend(draft, disabledReason)) return;
    const text = draft;
    change("");
    setError(null);
    client
      .send({ chatId, text })
      .then(({ messageId }) => {
        onSent({ messageId, text });
      })
      .catch((e: unknown) => {
        setError(e instanceof Error ? e.message : String(e));
        if (getDraft(chatId) === "") {
          setDraft(chatId, text);
          setDraftState((current) => (current === "" ? text : current));
        }
      });
  };

  const interrupt = () => {
    void client.interrupt(chatId).catch((e: unknown) => {
      setError(e instanceof Error ? e.message : String(e));
    });
  };

  const keyDown = (event: KeyboardEvent<HTMLTextAreaElement>) => {
    const last = lastMessage(transcript.items, transcript.queue);
    const action = composerKeyAction(
      {
        key: event.key,
        shiftKey: event.shiftKey,
        ctrlKey: event.ctrlKey,
        altKey: event.altKey,
        metaKey: event.metaKey,
        isComposing: event.nativeEvent.isComposing,
      },
      { draft, running, disabledReason, lastMessage: last },
    );
    if (action === "default") return;
    event.preventDefault();
    if (action === "send") send();
    else if (action === "interrupt") interrupt();
    else if (action === "cycleMode") changeMode(chatId, transcript.permissionMode, nextMode(transcript.permissionMode), setError);
    else if (action === "recall" && last) {
      change(last);
      requestAnimationFrame(() => {
        input.current?.setSelectionRange(last.length, last.length);
      });
    }
  };

  return (
    <div className="orch-composer" data-testid="chat-composer">
      <QueueChips chatId={chatId} queue={transcript.queue} />
      <div className="orch-composer__box">
        <TextArea
          ref={input}
          className="orch-composer__input"
          value={draft}
          onValueChange={change}
          onKeyDown={keyDown}
          autoGrow
          rows={1}
          maxRows={1000}
          disabled={disabledReason !== null}
          placeholder={disabledReason ?? (running ? "Queue a message for when Claude finishes" : "Message Claude")}
          aria-label="Message"
        />
        {running ? (
          <Button size="sm" label="Stop" title="Interrupt the running turn (Esc)" onClick={interrupt} />
        ) : (
          <Button
            size="sm"
            variant="primary"
            label="Send"
            title="Send (Enter); Shift+Enter adds a line"
            disabled={!canSend(draft, disabledReason)}
            onClick={send}
          />
        )}
      </div>
      {(error ?? disabledReason) && <div className="orch-composer__status orch-chat__meta">{error ?? disabledReason}</div>}
      <FooterBar chatId={chatId} transcript={transcript} disabled={disabledReason !== null} onError={setError} />
    </div>
  );
}
