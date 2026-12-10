import { Button, Checkbox, TextArea } from "@mindattic/electron-react";
import { useEffect, useRef, useState, type ClipboardEvent, type KeyboardEvent } from "react";
import { attachmentsPayload, imageAttachment } from "../chat/composer/attachments";
import { chatClient } from "../chat/useTranscript";
import { host } from "../host";
import { newlyWaiting } from "../notices/toastBridge";
import {
  base64Of,
  canSend,
  composeTargets,
  focusesBox,
  imagePlaceholder,
  insertPlaceholders,
  passthroughKey,
  sendResultText,
  sendsOnKey,
  sendToChats,
  sentAnywhere,
  splitTargets,
  type PastedImage,
} from "./compose";

interface DraftImage {
  readonly blob: Blob;
  readonly url: string;
}

/** The clipboard's images through the async clipboard API (Alt+V); none when it holds none or can't be read. */
async function clipboardImages(): Promise<Blob[]> {
  try {
    const items = await navigator.clipboard.read();
    const blobs: Blob[] = [];
    for (const item of items) {
      const type = item.types.find((t) => t.startsWith("image/"));
      if (type) blobs.push(await item.getType(type));
    }
    return blobs;
  } catch {
    return [];
  }
}

export interface PromptComposeProps {
  /** The CLIs chosen at first; the person can add or take off any. */
  readonly initialTargets?: readonly string[];
}

/**
 * WPF's compose box (PromptComposeBox, MainWindow.PromptCompose.cs): the draft of the next prompt for one or more CLIs, terminal
 * and chat alike. Enter sends, Shift+Enter is a newline, Alt+V (or a paste holding images and no text) attaches the clipboard's
 * images as [Image #k] placeholders with thumbnails. A chosen CLI (any, with none chosen) that starts waiting focuses the box.
 * Send queues the draft on the chosen terminal CLIs (cmd.prompts.queue, M.ORCH-T4050) and sends it to the chosen chat CLIs
 * through ChatHost's chat.send, the pasted images as image attachments (M.ORCH-T4069). While the draft is empty and one local
 * terminal CLI is chosen, Enter, Esc, the arrows, Tab, Shift+Tab and Ctrl+C go to that CLI through cmd.term.key (M.ORCH-T4189).
 */
export function PromptCompose({ initialTargets = [] }: PromptComposeProps) {
  const tabs = host.useHostState("tabs");
  const waiting = host.useHostState("waiting");
  const [text, setText] = useState("");
  const [images, setImages] = useState<readonly DraftImage[]>([]);
  const [targets, setTargets] = useState<ReadonlySet<string>>(() => new Set(initialTargets));
  const [message, setMessage] = useState("");
  const [sending, setSending] = useState(false);
  const queue = host.useHostCall("cmd.prompts.queue");
  const termKey = host.useHostCall("cmd.term.key");
  const all = composeTargets(tabs);
  const chosen = splitTargets(targets, all);
  const box = useRef<HTMLTextAreaElement>(null);
  const seen = useRef<ReadonlySet<string> | undefined>(undefined);
  const latestTargets = useRef(targets);
  useEffect(() => {
    latestTargets.current = targets;
  }, [targets]);
  useEffect(() => {
    if (!waiting) return;
    const fresh = newlyWaiting(seen.current, waiting.keys);
    seen.current = new Set(waiting.keys);
    if (focusesBox(fresh, latestTargets.current)) box.current?.focus();
  }, [waiting]);
  const imagesRef = useRef(images);
  useEffect(() => {
    imagesRef.current = images;
  }, [images]);
  useEffect(() => () => {
    for (const image of imagesRef.current) URL.revokeObjectURL(image.url);
  }, []);

  const attach = (blobs: readonly Blob[]) => {
    if (blobs.length === 0) return;
    const area = box.current;
    const start = area?.selectionStart ?? text.length;
    const end = area?.selectionEnd ?? text.length;
    const next = insertPlaceholders(text, start, end, images.length + 1, blobs.length);
    setImages([...images, ...blobs.map((blob) => ({ blob, url: URL.createObjectURL(blob) }))]);
    setText(next.text);
    requestAnimationFrame(() => area?.setSelectionRange(next.caret, next.caret));
  };
  const onPaste = (event: ClipboardEvent<HTMLTextAreaElement>) => {
    const files = [...event.clipboardData.files].filter((file) => file.type.startsWith("image/"));
    if (files.length === 0 || event.clipboardData.getData("text").length > 0) return;
    event.preventDefault();
    attach(files);
  };
  const send = async () => {
    if (sending || !canSend(text)) return;
    if (chosen.terminals.length === 0 && chosen.chats.length === 0) {
      setMessage("Choose a CLI to send it to.");
      return;
    }
    setSending(true);
    try {
      const pasted: PastedImage[] = await Promise.all(
        images.map(async (image, i) => ({
          name: imagePlaceholder(i + 1),
          mime: image.blob.type || "image/png",
          dataBase64: await base64Of(image.blob),
          bytes: image.blob.size,
        })),
      );
      const attachments = attachmentsPayload(pasted.map((image) => imageAttachment(image.name, image.mime, image.dataBase64, image.bytes)));
      const [queued, chats] = await Promise.all([
        chosen.terminals.length > 0
          ? queue.call({ sessionIds: chosen.terminals, text, images: pasted.map(({ name, mime, dataBase64 }) => ({ name, mime, dataBase64 })) })
          : undefined,
        sendToChats((params) => chatClient().send(params), chosen.chats, text, attachments),
      ]);
      if (sentAnywhere(queued, chats)) {
        for (const image of images) URL.revokeObjectURL(image.url);
        setImages([]);
        setText("");
      }
      setMessage(sendResultText(queued, chats));
    } catch (error: unknown) {
      setMessage(error instanceof Error ? error.message : String(error));
    } finally {
      setSending(false);
    }
  };
  const onKeyDown = (event: KeyboardEvent<HTMLTextAreaElement>) => {
    const passed = passthroughKey(
      { key: event.key, shiftKey: event.shiftKey, ctrlKey: event.ctrlKey, altKey: event.altKey, metaKey: event.metaKey, isComposing: event.nativeEvent.isComposing },
      { text, images: images.length },
      all.filter((target) => targets.has(target.id)),
      tabs,
    );
    if (passed) {
      event.preventDefault();
      void termKey.call(passed).then(
        (written) => { if (!written) setMessage("The CLI didn't take the key."); },
        (error: unknown) => { setMessage(error instanceof Error ? error.message : String(error)); },
      );
    } else if (event.altKey && event.key.toLowerCase() === "v") {
      event.preventDefault();
      void clipboardImages().then(attach);
    } else if (sendsOnKey({ key: event.key, shiftKey: event.shiftKey, isComposing: event.nativeEvent.isComposing })) {
      event.preventDefault();
      void send();
    }
  };
  const toggle = (id: string, on: boolean) => {
    const next = new Set(targets);
    if (on) next.add(id);
    else next.delete(id);
    setTargets(next);
  };

  return (
    <section className="orch-compose" aria-label="Compose a prompt" data-testid="prompt-compose">
      <div className="orch-compose__targets" role="group" aria-label="Send to">
        {all.map((target) => (
          <Checkbox key={target.id} checked={targets.has(target.id)} onCheckedChange={(on) => { toggle(target.id, on); }}>
            {target.label}
            {target.kind === "chat" ? " (chat)" : ""}
          </Checkbox>
        ))}
      </div>
      {images.length > 0 && (
        <div className="orch-compose__images" aria-label="Attached images">
          {images.map((image, i) => (
            <img key={image.url} className="orch-compose__thumb" src={image.url} alt={imagePlaceholder(i + 1)}
              title={`${imagePlaceholder(i + 1)} · ${Math.ceil(image.blob.size / 1024).toLocaleString()} KB`} />
          ))}
        </div>
      )}
      <div className="orch-compose__row">
        <TextArea
          ref={box}
          className="orch-compose__text"
          aria-label="Prompt"
          placeholder="Type a prompt. Enter sends, Shift+Enter is a new line, Alt+V attaches the clipboard's images."
          value={text}
          onValueChange={setText}
          onPaste={onPaste}
          onKeyDown={onKeyDown}
          autoGrow
          maxRows={8}
          rows={2}
        />
        <Button
          variant="primary"
          disabled={sending || !canSend(text) || targets.size === 0}
          title="Send it to the chosen CLIs"
          onClick={() => { void send(); }}
        >
          Send
        </Button>
      </div>
      {message && (
        <p className="orch-compose__note" role="status">{message}</p>
      )}
    </section>
  );
}
