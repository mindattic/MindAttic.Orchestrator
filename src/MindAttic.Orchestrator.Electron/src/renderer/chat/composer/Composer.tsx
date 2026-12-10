import { Button, TextArea } from "@mindattic/electron-react";
import { useEffect, useRef, useState, useSyncExternalStore, type KeyboardEvent } from "react";
import type { ChatCommand, ChatFileMatch } from "../../../shared/chat-contract";
import type { Transcript } from "../model/transcript";
import { chatClient, type SentMessage } from "../useTranscript";
import {
  commandPicker,
  commandText,
  completionTrigger,
  filterCommands,
  insertCompletion,
  mentionSearchDelayMs,
  mentionSearchLimit,
  mentionText,
  moveActive,
  triggerKey,
} from "./caret";
import { CompletionPopup, type CompletionRow } from "./CompletionPopup";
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
 * chat); the box grows to 40% of the page. The footer bar under it holds the pickers and the cost. Typing @ searches the
 * chat's folder and / at the start lists the session's commands, in a popup over the box (M.ORCH-T3675).
 */
export function Composer({ chatId, transcript, onSent }: ComposerProps) {
  const client = chatClient();
  const status = useSyncExternalStore(client.connection.status.subscribe, client.connection.status.getSnapshot);
  const disabledReason = composerDisabledReason(status.state);
  const [draft, setDraftState] = useState(() => getDraft(chatId));
  const [error, setError] = useState<string | null>(null);
  const input = useRef<HTMLTextAreaElement>(null);
  const root = useRef<HTMLDivElement>(null);
  const running = transcript.streaming;
  const [caret, setCaret] = useState(() => getDraft(chatId).length);
  const [dismissed, setDismissed] = useState<string | null>(null);
  const [highlight, setHighlight] = useState({ of: "", index: 0 });
  const [files, setFiles] = useState<readonly ChatFileMatch[]>([]);
  const [commands, setCommands] = useState<readonly ChatCommand[]>([]);

  const trigger = disabledReason === null ? completionTrigger(draft, caret) : null;
  const popupKey = triggerKey(trigger);
  const popup = trigger && popupKey !== dismissed ? trigger : null;
  const popupId = popup ? `${popupKey ?? ""}|${popup.query}` : "";
  const active = highlight.of === popupId ? highlight.index : 0;
  const setActive = (index: number) => {
    setHighlight({ of: popupId, index });
  };
  const mentionQuery = popup?.kind === "mention" ? popup.query : null;
  const commandRows = popup?.kind === "slash" ? filterCommands(commands, popup.query) : [];
  const rows: CompletionRow[] =
    popup?.kind === "mention"
      ? files.map((f) => ({ key: f.path, label: f.path }))
      : commandRows.map((c) => ({
          key: c.name,
          label: commandText(c.name) + (c.argumentHint ? ` ${c.argumentHint}` : ""),
          detail: c.description,
        }));

  useEffect(() => {
    let live = true;
    client
      .commands(chatId)
      .then((list) => {
        if (live) setCommands(list);
      })
      .catch(() => undefined);
    return () => {
      live = false;
    };
  }, [client, chatId, transcript.model]);

  useEffect(() => {
    if (mentionQuery === null) return;
    let live = true;
    const timer = setTimeout(() => {
      client
        .searchFiles({ chatId, query: mentionQuery, limit: mentionSearchLimit })
        .then((matches) => {
          if (live) setFiles(matches);
        })
        .catch(() => {
          if (live) setFiles([]);
        });
    }, mentionSearchDelayMs);
    return () => {
      live = false;
      clearTimeout(timer);
    };
  }, [client, chatId, mentionQuery]);

  const track = (text: string, at: number) => {
    setCaret(at);
    if (completionTrigger(text, at) === null) setDismissed(null);
  };

  const placeCaret = (at: number) => {
    setCaret(at);
    requestAnimationFrame(() => {
      input.current?.setSelectionRange(at, at);
    });
  };

  const change = (text: string) => {
    setDraftState(text);
    setDraft(chatId, text);
    track(text, input.current?.selectionStart ?? text.length);
  };

  const pick = (index: number) => {
    if (!popup) return;
    if (popup.kind === "mention") {
      const file = files[index];
      if (!file) return;
      const next = insertCompletion(draft, popup, mentionText(file.path));
      change(next.text);
      placeCaret(next.caret);
      return;
    }
    const command = commandRows[index];
    if (!command) return;
    const picker = commandPicker(command.name);
    if (picker) {
      const rest = draft.slice(popup.end).trimStart();
      change(rest);
      placeCaret(0);
      root.current?.querySelector<HTMLElement>(`[aria-label="${picker === "model" ? "Model" : "Permission mode"}"]`)?.click();
      return;
    }
    const next = insertCompletion(draft, popup, commandText(command.name));
    change(next.text);
    placeCaret(next.caret);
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
      { draft, running, disabledReason, lastMessage: last, popupRows: popup ? rows.length : 0 },
    );
    if (action === "default") return;
    event.preventDefault();
    if (action === "popupUp") setActive(moveActive(active, -1, rows.length));
    else if (action === "popupDown") setActive(moveActive(active, 1, rows.length));
    else if (action === "popupPick") pick(active);
    else if (action === "popupClose") setDismissed(popupKey);
    else if (action === "send") send();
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
    <div ref={root} className="orch-composer" data-testid="chat-composer">
      <QueueChips chatId={chatId} queue={transcript.queue} />
      <div className="orch-composer__box">
        {popup && (
          <CompletionPopup
            label={popup.kind === "mention" ? "Files" : "Commands"}
            rows={rows}
            active={active}
            emptyText={popup.kind === "mention" ? "No matching files" : "No matching commands"}
            onPick={pick}
            onHover={setActive}
          />
        )}
        <TextArea
          ref={input}
          className="orch-composer__input"
          value={draft}
          onValueChange={change}
          onKeyDown={keyDown}
          onSelect={(event) => {
            track(draft, event.currentTarget.selectionStart);
          }}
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
