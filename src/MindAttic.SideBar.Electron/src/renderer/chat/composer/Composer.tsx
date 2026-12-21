import { Button, TextArea, usePlatform } from "@mindattic/electron-react";
import {
  useEffect,
  useRef,
  useState,
  useSyncExternalStore,
  type ClipboardEvent,
  type DragEvent,
  type KeyboardEvent,
} from "react";
import type { ChatCommand, ChatFileMatch } from "../../../shared/chat-contract";
import { orchestratorNative } from "../../native";
import type { Transcript } from "../model/transcript";
import { chatClient, type SentMessage } from "../useTranscript";
import { AttachmentChips } from "./AttachmentChips";
import {
  addAttachments,
  attachmentPlan,
  attachmentsPayload,
  base64Of,
  fileAttachment,
  getAttachments,
  imageAttachment,
  removeAttachment,
  setAttachments,
  type ComposerAttachment,
  clipboardImageFiles,
} from "./attachments";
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
import { CliStatusLine, CliWorkingLine, runCliCommand } from "../CliChrome";
import { useCliVerbose } from "../cliContext";
import { parseCliCommand, withBashContext, type ShellRun, historyMatch } from "../cliMode";
import { nextMode } from "./footer";
import { canSend, composerDisabledReason, composerKeyAction, getDraft, lastMessage, setDraft } from "./keys";
import { changeMode } from "./ModePicker";
import { QueueChips } from "./QueueChips";
import { isReadOnly, noteForbidden, subscribeReadOnly } from "../peerChat";

export interface ComposerProps {
  readonly chatId: string;
  readonly transcript: Transcript;
  /** Called with each message ChatHost took, so its card shows the text. */
  readonly onSent: (message: SentMessage) => void;
  /** Claude-CLI mode (M.ORCH-T5510): a `>` prompt with no buttons, the working line over it, /model and /plan run here,
   * and Claude Code's status line under it in place of the pickers. */
  readonly cli?: boolean;
  /** The chat's folder, for the status line. */
  readonly cwd?: string;
}

/**
 * The chat's composer (M.ORCH-T3673): Enter sends, Shift+Enter adds a line, Esc (or Stop) interrupts the running turn,
 * Up in an empty box recalls the last message, Shift+Tab steps the permission mode (M.ORCH-T3676). A message sent while
 * Claude works waits as a queued chip until the turn ends. The draft is kept per chat for the session (mount it keyed by
 * chat); the box grows to 40% of the page. The footer bar under it holds the pickers and the cost. Typing @ searches the
 * chat's folder and / at the start lists the session's commands, in a popup over the box (M.ORCH-T3675). Images pasted,
 * dropped or picked, and files dropped or picked, wait as chips above the box and go with the next message (M.ORCH-T3674).
 */
export function Composer({ chatId, transcript, onSent, cli = false, cwd }: ComposerProps) {
  const client = chatClient(chatId);
  const status = useSyncExternalStore(client.connection.status.subscribe, client.connection.status.getSnapshot);
  const peerReadOnly = useSyncExternalStore(subscribeReadOnly, () => isReadOnly(chatId));
  const disabledReason = peerReadOnly
    ? "Read-only: the other machine doesn't let you send to this chat."
    : composerDisabledReason(status.state);
  const [draft, setDraftState] = useState(() => getDraft(chatId));
  const [error, setError] = useState<string | null>(null);
  /** The last /model or /plan's answer, shown as Claude Code's "⎿" line until the next message. */
  const [commandNote, setCommandNote] = useState<string | null>(null);
  /** Ctrl+R's search (M.ORCH-T5518): the text searched for and how many matches back; null when not searching. */
  const [search, setSearch] = useState<{ readonly query: string; readonly skip: number } | null>(null);
  /** Double-Esc's picker (M.ORCH-T5519): the highlighted earlier prompt, counted from the newest; null when closed. */
  const [rewindAt, setRewindAt] = useState<number | null>(null);
  const verboseMode = useCliVerbose();
  /** When the last Esc that did nothing else was pressed, for double-Esc; 0 for none. */
  const lastEscape = useRef(0);
  /** The prompts double-Esc can go back to, newest first. */
  const rewindable = transcript.items
    .flatMap((item) => (item.kind === "user" && item.text ? [{ messageId: item.messageId, text: item.text }] : []))
    .reverse();
  const rewindTo = (at: number) => {
    const target = rewindable[at];
    setRewindAt(null);
    if (!target) return;
    client
      .rewind(chatId, target.messageId, target.text)
      .then(() => {
        change(target.text);
        setCommandNote(null);
      })
      .catch((e: unknown) => {
        setError(e instanceof Error ? e.message : String(e));
      });
  };
  /** Bash-mode runs (`!command`, M.ORCH-T5515) shown under the transcript and sent with the next message. */
  const [shellRuns, setShellRuns] = useState<readonly ShellRun[]>([]);
  const input = useRef<HTMLTextAreaElement>(null);
  const root = useRef<HTMLDivElement>(null);
  const running = transcript.streaming;
  const [caret, setCaret] = useState(() => getDraft(chatId).length);
  const [dismissed, setDismissed] = useState<string | null>(null);
  const [highlight, setHighlight] = useState({ of: "", index: 0 });
  const [files, setFiles] = useState<readonly ChatFileMatch[]>([]);
  const [commands, setCommands] = useState<readonly ChatCommand[]>([]);
  const [attachments, setAttachmentsState] = useState(() => getAttachments(chatId));
  const shell = usePlatform();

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

  const keepAttachments = (list: readonly ComposerAttachment[]) => {
    setAttachments(chatId, list);
    setAttachmentsState(list);
  };

  const pathsOf = async (files: readonly File[]): Promise<readonly (string | undefined)[]> => {
    if (shell.pathForFile) return files.map((file) => shell.pathForFile?.(file) ?? undefined);
    const droppedPaths = orchestratorNative()?.droppedPaths;
    if (!droppedPaths) return files.map(() => undefined);
    return droppedPaths(files).catch(() => files.map(() => undefined));
  };

  /** Only files the user pasted, dropped or picked come here; an image is read, any other file goes by its path. */
  const attach = async (files: readonly File[]) => {
    if (files.length === 0 || disabledReason !== null) return;
    const paths = await pathsOf(files);
    const refusals: string[] = [];
    const incoming: ComposerAttachment[] = [];
    for (const [index, file] of files.entries()) {
      const plan = attachmentPlan({ name: file.name, type: file.type, size: file.size, path: paths[index] });
      if (plan.kind === "refused") refusals.push(plan.reason);
      else if (plan.kind === "file") incoming.push(fileAttachment(plan.path));
      else {
        try {
          const bytes = new Uint8Array(await file.arrayBuffer());
          incoming.push(imageAttachment(file.name, file.type, base64Of(bytes), bytes.length));
        } catch {
          refusals.push(`${file.name || "The image"} couldn't be read.`);
        }
      }
    }
    const added = addAttachments(getAttachments(chatId), incoming);
    keepAttachments(added.list);
    if (added.refused) refusals.push(added.refused);
    setError(refusals.length > 0 ? refusals.join(" ") : null);
  };

  const paste = (event: ClipboardEvent<HTMLTextAreaElement>) => {
    const files = Array.from(event.clipboardData.files);
    if (files.length === 0 || event.clipboardData.getData("text/plain") !== "") return;
    event.preventDefault();
    void attach(files);
  };

  const dragOver = (event: DragEvent<HTMLDivElement>) => {
    if (!event.dataTransfer.types.includes("Files") || disabledReason !== null) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = "copy";
  };

  const drop = (event: DragEvent<HTMLDivElement>) => {
    const files = Array.from(event.dataTransfer.files);
    if (files.length === 0) return;
    event.preventDefault();
    void attach(files);
  };

  const send = () => {
    if (!canSend(draft, disabledReason, attachments.length)) return;
    const command = cli && attachments.length === 0 ? parseCliCommand(draft) : undefined;
    if (command?.kind === "shell") {
      change("");
      setError(null);
      setCommandNote(null);
      client
        .shell(chatId, command.command)
        .then((result) => {
          const stderr = result.timedOut ? `${result.stderr}\nCommand timed out` : result.stderr;
          setShellRuns((runs) => [...runs, { command: command.command, stdout: result.stdout, stderr }]);
        })
        .catch((e: unknown) => {
          setError(e instanceof Error ? e.message : String(e));
        });
      return;
    }
    if (command) {
      change("");
      setError(null);
      runCliCommand(chatId, command, transcript.model, transcript.permissionMode)
        .then(setCommandNote)
        .catch((e: unknown) => {
          setError(e instanceof Error ? e.message : String(e));
        });
      return;
    }
    setCommandNote(null);
    const typed = draft;
    // Bash-mode runs go to Claude with this message, in the tags Claude Code records them in (M.ORCH-T5515).
    const text = cli ? withBashContext(shellRuns, typed) : typed;
    if (cli) setShellRuns([]);
    const sending = attachments;
    change("");
    keepAttachments([]);
    setError(null);
    client
      .send({ chatId, text, attachments: attachmentsPayload(sending) })
      .then(({ messageId }) => {
        onSent({ messageId, text: typed });
      })
      .catch((e: unknown) => {
        noteForbidden(chatId, e);
        setError(e instanceof Error ? e.message : String(e));
        if (getDraft(chatId) === "") {
          setDraft(chatId, typed);
          setDraftState((current) => (current === "" ? typed : current));
        }
        if (getAttachments(chatId).length === 0) keepAttachments(sending);
      });
  };

  const interrupt = () => {
    void client.interrupt(chatId).catch((e: unknown) => {
      setError(e instanceof Error ? e.message : String(e));
    });
  };

  const keyDown = (event: KeyboardEvent<HTMLTextAreaElement>) => {
    if (rewindAt !== null) {
      // The rewind picker has the keys while it is open: Up and Down move, Enter goes back, Esc closes it.
      event.preventDefault();
      if (event.key === "ArrowUp") setRewindAt(Math.min(rewindAt + 1, rewindable.length - 1));
      else if (event.key === "ArrowDown") setRewindAt(Math.max(rewindAt - 1, 0));
      else if (event.key === "Enter") rewindTo(rewindAt);
      else if (event.key === "Escape") setRewindAt(null);
      return;
    }
    if (search && event.key === "Escape") {
      // Esc leaves the search and puts back what was typed, as Claude Code's Ctrl+R does.
      event.preventDefault();
      change(search.query);
      setSearch(null);
      return;
    }
    if (search && !(event.key === "r" || event.key === "R")) setSearch(null);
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
      {
        draft,
        running,
        disabledReason,
        lastMessage: last,
        popupRows: popup ? rows.length : 0,
        attachments: attachments.length,
        selection: event.currentTarget.selectionStart !== event.currentTarget.selectionEnd,
        ...(event.key === "Escape" && lastEscape.current > 0 ? { escapeAgoMs: event.timeStamp - lastEscape.current } : {}),
      },
    );
    lastEscape.current = event.key === "Escape" && action === "default" ? Math.max(1, event.timeStamp) : 0;
    if (action === "default") return;
    event.preventDefault();
    if (action === "popupUp") setActive(moveActive(active, -1, rows.length));
    else if (action === "popupDown") setActive(moveActive(active, 1, rows.length));
    else if (action === "popupPick") pick(active);
    else if (action === "popupClose") setDismissed(popupKey);
    else if (action === "send") send();
    else if (action === "interrupt") interrupt();
    else if (action === "toggleVerbose") {
      setCommandNote(verboseMode.verbose ? null : "Showing detailed transcript · Ctrl+O to toggle");
      verboseMode.toggle();
    } else if (action === "rewind") {
      if (rewindable.length > 0 && !running) setRewindAt(0);
    } else if (action === "searchHistory") {
      const query = search?.query ?? draft;
      const skip = search ? search.skip + 1 : 0;
      const history = transcript.items.flatMap((item) => (item.kind === "user" && item.text ? [item.text] : []));
      const found = historyMatch(history, query, skip);
      if (found !== undefined) {
        change(found);
        setSearch({ query, skip });
      } else if (!search) {
        setSearch({ query, skip: -1 });
      }
    } else if (action === "clearDraft") {
      change("");
      setCommandNote(null);
    } else if (action === "pasteImage") {
      clipboardImageFiles()
        .then((images) => {
          if (images.length === 0) setError("The clipboard holds no image.");
          else void attach(images);
        })
        .catch((e: unknown) => {
          setError(`The clipboard couldn't be read: ${e instanceof Error ? e.message : String(e)}`);
        });
    } else if (action === "cycleMode") changeMode(chatId, transcript.permissionMode, nextMode(transcript.permissionMode), setError);
    else if (action === "recall" && last) {
      change(last);
      requestAnimationFrame(() => {
        input.current?.setSelectionRange(last.length, last.length);
      });
    }
  };

  return (
    <div ref={root} className="orch-composer" data-testid="chat-composer" onDragOver={dragOver} onDrop={drop}>
      <QueueChips chatId={chatId} queue={transcript.queue} />
      <AttachmentChips
        attachments={attachments}
        onRemove={(id) => {
          keepAttachments(removeAttachment(getAttachments(chatId), id));
        }}
      />
      {cli &&
        shellRuns.map((run, i) => (
          <div key={i} className="orch-cli__shell">
            <div className="orch-cli__shell-command">! {run.command}</div>
            <pre className="orch-cli__shell-output">⎿  {(run.stdout + (run.stderr ? `\n${run.stderr}` : "")).replace(/\s+$/, "") || "(No content)"}</pre>
          </div>
        ))}
      {cli && running && <CliWorkingLine />}
      {cli && commandNote && <div className="orch-cli__note">⎿  {commandNote}</div>}
      {rewindAt !== null && (
        <div className="orch-cli__rewind" data-testid="chat-rewind" role="listbox" aria-label="Rewind">
          <div className="orch-cli__note">Rewind: go back to before which message? (↑↓ to pick, Enter to go back, Esc to cancel)</div>
          {rewindable
            .slice(0, 12)
            .map((entry, i) => (
              <div
                key={entry.messageId}
                role="option"
                aria-selected={i === rewindAt}
                className={i === rewindAt ? "orch-cli__rewind-row orch-cli__rewind-row--on" : "orch-cli__rewind-row"}
                onMouseDown={(e) => {
                  e.preventDefault();
                  rewindTo(i);
                }}
              >
                {i === rewindAt ? "❯ " : "  "}
                {entry.text.split(/\r?\n/, 1)[0]}
              </div>
            ))
            .reverse()}
        </div>
      )}
      {search && (
        <div className="orch-cli__note" data-testid="chat-history-search">
          search prompts: {search.query || "…"}
          {search.skip < 0 ? " (no match)" : ""}
        </div>
      )}
      <div className="orch-composer__box">
        {cli && (
          <span className={draft.trimStart().startsWith("!") ? "orch-cli__prompt orch-cli__prompt--bash" : "orch-cli__prompt"} aria-hidden>
            {draft.trimStart().startsWith("!") ? "!" : ">"}
          </span>
        )}
        {/* No Attach button (owner, 2026-12-12, M.ORCH-T4902): images and files go in by pasting into the box or dropping on it. */}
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
          onPaste={paste}
          onSelect={(event) => {
            track(draft, event.currentTarget.selectionStart);
          }}
          autoGrow
          rows={1}
          maxRows={1000}
          disabled={disabledReason !== null}
          placeholder={disabledReason ?? (cli ? "" : running ? "Queue a message for when Claude finishes" : "Message Claude")}
          aria-label="Message"
        />
        {cli ? null : running ? (
          <Button size="sm" title="Interrupt the running turn (Esc)" onClick={interrupt}>
            Stop
          </Button>
        ) : (
          <Button
            size="sm"
            variant="primary"
            title="Send (Enter); Shift+Enter adds a line"
            disabled={!canSend(draft, disabledReason, attachments.length)}
            onClick={send}
          >
            Send
          </Button>
        )}
      </div>
      {(error ?? disabledReason) && <div className="orch-composer__status orch-chat__meta">{error ?? disabledReason}</div>}
      {cli ? (
        <CliStatusLine
          chatId={chatId}
          model={transcript.model}
          cwd={cwd}
          mode={transcript.permissionMode}
          refreshKey={`${String(transcript.items.length)}|${String(transcript.streaming)}`}
        />
      ) : (
        <FooterBar chatId={chatId} transcript={transcript} disabled={disabledReason !== null} onError={setError} />
      )}
    </div>
  );
}
