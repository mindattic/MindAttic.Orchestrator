import { ContextMenu, EmptyState, IconButton, ListView, Tooltip, type ContextMenuProps, type ListRowState } from "@mindattic/electron-react";
import { useEffect, useState } from "react";
import { host } from "../host";
import { PromptCompose } from "./PromptCompose";
import { canChange, dropIndex, editedText, imageLabel, itemToolTip, queueMenu, queueTitle, stepIndex, type PromptQueue, type QueuedImage, type QueuedPrompt } from "./promptQueue";
import { showQueue } from "./queueCommands";

const glyph = { open: "", closed: "", up: "", down: "", send: "", remove: "" } as const;

/** A queued image as a thumbnail of its bytes (cmd.prompts.image, M.ORCH-T4029); its caption until they come, or when they can't. */
export function QueuedThumb({ sessionId, image }: { readonly sessionId: string; readonly image: QueuedImage }) {
  const read = host.useHostCall("cmd.prompts.image");
  useEffect(() => {
    void read.call({ sessionId, sha256: image.sha256, ext: image.ext });
    // Once per image: a queued image's bytes never change under its hash.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [sessionId, image.sha256]);
  const label = imageLabel(image);
  return (
    <span className="orch-queue__thumb" data-picture={read.data ? true : undefined} title={`${image.sha256.slice(0, 12)} · ${label}`}>
      {read.data ? <img src={read.data} alt={label} /> : label}
    </span>
  );
}

/**
 * One CLI's queued prompts under a toggle header, as WPF's PromptQueuePanel: drag reorders, the kit commands of queueCommands.ts
 * (Alt+Up/Down, F2, Delete) act on the selected row, and a right click or the Menu key opens its Edit and Cancel menu. F2, a
 * double-click and the menu's Edit turn the row's text into a box: Enter sends it (cmd.prompts.edit), Esc or leaving the box
 * drops it, as WPF's BeginQueueEdit and EndQueueEdit.
 */
export function PromptQueueList({ queue, title }: { readonly queue: PromptQueue; readonly title?: string }) {
  const [open, setOpen] = useState(true);
  const [selected, setSelected] = useState<ReadonlySet<string>>(() => new Set());
  const reorder = host.useHostCall("cmd.prompts.reorder");
  const remove = host.useHostCall("cmd.prompts.remove");
  const deliverNow = host.useHostCall("cmd.prompts.deliverNow");
  const editText = host.useHostCall("cmd.prompts.edit");
  const [editing, setEditing] = useState<string | undefined>();
  const { sessionId, items } = queue;

  const moveTo = (item: QueuedPrompt, index: number | undefined) => {
    if (index !== undefined) void reorder.call({ sessionId, itemId: item.id, index });
  };
  const cancel = (item: QueuedPrompt) => void remove.call({ sessionId, itemId: item.id });
  const edit = (item: QueuedPrompt) => {
    if (canChange(item)) setEditing(item.id);
  };
  const endEdit = (item: QueuedPrompt, draft: string | undefined) => {
    setEditing(undefined);
    const text = draft === undefined ? undefined : editedText(item, draft);
    if (text !== undefined) void editText.call({ sessionId, itemId: item.id, text });
  };
  const selectedId = [...selected][0];
  useEffect(() => showQueue(sessionId, { items, selected: selectedId, moveTo, cancel, edit }));
  const rowMenu: ContextMenuProps["items"] = (event) => {
    const row = event.target instanceof Element ? event.target.closest("[data-queue-item]") : null;
    const id = row?.getAttribute("data-queue-item") ?? selectedId;
    const item = items.find((entry) => entry.id === id);
    if (!item) return [];
    setSelected(new Set([item.id]));
    return queueMenu(item).map((entry) => ({ ...entry, onSelect: () => { (entry.id === "cancel" ? cancel : edit)(item); } }));
  };

  const renderItem = (item: QueuedPrompt, _state: ListRowState) => {
    const locked = !canChange(item);
    return (
      <Tooltip content={itemToolTip(item)}>
        <div className="orch-queue__item" data-sending={locked || undefined} data-testid="prompt-queue-item" data-queue-item={item.id}>
          <div className="orch-queue__main">
            {editing === item.id && !locked ? (
              <input
                className="orch-queue__edit"
                aria-label="Queued prompt's text"
                defaultValue={item.text}
                autoFocus
                onFocus={(event) => { event.currentTarget.select(); }}
                onKeyDown={(event) => {
                  event.stopPropagation();
                  if (event.key === "Enter") endEdit(item, event.currentTarget.value);
                  else if (event.key === "Escape") endEdit(item, undefined);
                }}
                onDoubleClick={(event) => { event.stopPropagation(); }}
                onBlur={() => { endEdit(item, undefined); }}
              />
            ) : (
              <span className="orch-queue__text">{item.text}</span>
            )}
            {item.images.length > 0 && (
              <span className="orch-queue__images" aria-label="Attached images">
                {item.images.map((image) => (
                  <QueuedThumb key={image.sha256} sessionId={sessionId} image={image} />
                ))}
              </span>
            )}
          </div>
          <span className="orch-queue__by">{item.by}</span>
          <span className="orch-queue__actions">
            <IconButton icon={glyph.up} label="Move up" disabled={locked || stepIndex(items, item.id, -1) === undefined} onClick={() => { moveTo(item, stepIndex(items, item.id, -1)); }} />
            <IconButton icon={glyph.down} label="Move down" disabled={locked || stepIndex(items, item.id, 1) === undefined} onClick={() => { moveTo(item, stepIndex(items, item.id, 1)); }} />
            <IconButton icon={glyph.send} label="Send next" disabled={locked} onClick={() => void deliverNow.call({ sessionId, itemId: item.id })} />
            <IconButton icon={glyph.remove} label="Remove" disabled={locked} onClick={() => { cancel(item); }} />
          </span>
        </div>
      </Tooltip>
    );
  };

  return (
    <section className="orch-queue" aria-label={title ?? "Prompt queue"}>
      <button type="button" className="orch-queue__header" aria-expanded={open} onClick={() => { setOpen(!open); }}
        title={open ? "Hide the prompt queue" : "Show the prompt queue"}>
        <span className="ma-icon" aria-hidden="true">{open ? glyph.open : glyph.closed}</span>
        {title && <span className="orch-queue__title">{title}</span>}
        <span className="orch-queue__count">{queue.countText}</span>
      </button>
      {open && (
        <ContextMenu label="Queued prompt" items={rowMenu}>
          <ListView
            className="orch-queue__list"
            label="Prompt queue"
            data-queue={sessionId}
            selectedKeys={selected}
            onSelectionChange={setSelected}
            items={items}
            getKey={(item) => item.id}
            getLabel={(item) => item.text}
            renderItem={renderItem}
            onActivate={edit}
            rowHeight={items.some((item) => item.images.length > 0) ? 52 : 32}
            style={{ height: Math.min(items.length, 5) * (items.some((item) => item.images.length > 0) ? 52 : 32) + 4 }}
            draggableRows
            onItemsDrop={(drop) => {
              const item = items.find((entry) => entry.id === drop.keys[0]);
              if (item) moveTo(item, dropIndex(items, drop));
            }}
          />
        </ContextMenu>
      )}
    </section>
  );
}

/** panel/prompts: every CLI's prompt queue (the prompts slice), each under its own toggle header. */
export function PromptQueuePanel() {
  const prompts = host.useHostState("prompts");
  const tabs = host.useHostState("tabs");
  if (!prompts) return <EmptyState title="Prompt queue" description="Connecting to the backend..." />;
  return (
    <div className="orch-queue-panel" data-testid="prompt-queue-panel">
      {prompts.queues.length === 0 ? <EmptyState title="Prompt queue" description="No CLI has a prompt queued." /> : null}
      {prompts.queues.map((queue) => (
        <PromptQueueList key={queue.sessionId} queue={queue} title={queueTitle(queue.sessionId, tabs)} />
      ))}
      <PromptCompose />
    </div>
  );
}
