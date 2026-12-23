import { Badge, Modal } from "@mindattic/electron-react";
import { useEffect, useMemo, useRef, useState, type KeyboardEvent } from "react";
import { SLIDE_IN_EVENT } from "../../shared/slide";
import { host } from "../host";
import { tabStatusKind, tabStatusOf } from "../theme/variants";
import { FIND_LIMIT, findableClis, findClis, findHeading, finderKeyAction, type FoundCli } from "./finder";
import { doingBySession, ticketChipText, ticketsByTab } from "./cliActivity";
import { useCliPrefs } from "./cliPrefs";
import { useFocusTab } from "./useFocusTab";
import { useWaitedMs, waitLabel } from "./waitClock";
import { useFocusMode } from "./focusMode";
import { setHoveredCli } from "./hoverPreview";
import { sayKeys } from "./keysSent";

/**
 * The slide-in sidebar's Find (M.ORCH-T5121), in a modal since M.ORCH-T5237: the square search button beside the cog opens it,
 * as do Ctrl+F and typing a letter or digit anywhere in the sidebar outside a field (that key is its first). With nothing typed
 * it lists the CLIs waiting on you, across every person; typing narrows every CLI here by repo or person. Enter (or a click)
 * brings the highlighted CLI's window forward (Shift+Enter: alone, every other CLI window minimised) and closes Find, the
 * arrows move the highlight, and with nothing typed 1-9 pick one straight away. Sliding the sidebar in again closes it.
 */
export function FindButton() {
  const [open, setOpen] = useState(false);
  const [seed, setSeed] = useState("");
  useEffect(() => {
    const slidIn = () => {
      setOpen(false);
    };
    const key = (event: globalThis.KeyboardEvent) => {
      if (open) return;
      const ctrlF = (event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === "f";
      const typed = !event.ctrlKey && !event.metaKey && !event.altKey && /^[\p{L}\p{N}@]$/u.test(event.key);
      if (!ctrlF && !typed) return;
      const at = event.target instanceof Element ? event.target : null;
      if (at?.closest("input, textarea, select, [contenteditable='true'], [role='dialog']")) return;
      event.preventDefault();
      setSeed(typed ? event.key : "");
      setOpen(true);
    };
    globalThis.addEventListener(SLIDE_IN_EVENT, slidIn);
    globalThis.addEventListener("keydown", key);
    return () => {
      globalThis.removeEventListener(SLIDE_IN_EVENT, slidIn);
      globalThis.removeEventListener("keydown", key);
    };
  }, [open]);
  const close = () => {
    setOpen(false);
  };
  return (
    <>
      <button
        type="button"
        className="orch-topbar__button orch-find__button"
        aria-label="Find a CLI"
        aria-haspopup="dialog"
        aria-expanded={open}
        title="Find a CLI by repo, person or ticket (Ctrl+F, or just start typing)"
        onClick={() => {
          setSeed("");
          setOpen(true);
        }}
      >
        <span className="ma-icon" aria-hidden="true">
          {"\uE721"}
        </span>
      </button>
      <Modal open={open} onClose={close} title="Find a CLI" size="md" className="orch-find__modal">
        {open && <CliFinder initialQuery={seed} onDone={close} />}
      </Modal>
    </>
  );
}

/** Find's search box and results, inside FindButton's modal; onDone closes it once a CLI is brought forward. */
export function CliFinder({ initialQuery = "", onDone }: { readonly initialQuery?: string; readonly onDone?: () => void }) {
  const machines = host.useHostState("sidebar")?.machines;
  const focusTab = useFocusTab();
  const focusMode = useFocusMode();
  const answer = host.useHostCall("cmd.cli.answer");
  const notices = host.useHostState("notifications")?.toasts;
  const activity = host.useHostState("activity")?.rows;
  const prefs = useCliPrefs();
  const tickets = useMemo(() => ticketsByTab((notices ?? []).map((toast) => toast.row)), [notices]);
  const doing = useMemo(() => doingBySession(activity ?? []), [activity]);
  const [query, setQuery] = useState(initialQuery);
  const [highlight, setHighlight] = useState(0);
  const input = useRef<HTMLInputElement>(null);
  const answering = useRef(false);
  const sendAnswer = async (cli: FoundCli, yes: boolean) => {
    if (answering.current) return;
    answering.current = true;
    try {
      sayKeys(await answer.call({ tabId: cli.tabId, yes, promptId: cli.askingId ?? null }), cli.title);
    } finally {
      answering.current = false;
    }
  };

  const all = useMemo(() => findableClis(machines), [machines]);
  const found = useMemo(
    () =>
      findClis(all, query, {
        ticketOf: (tabId) => tickets.get(tabId),
        doingOf: (tabId) => doing.get(tabId),
        pinned: prefs.pinned,
      }),
    [all, query, tickets, doing, prefs.pinned],
  );
  const at = Math.min(highlight, Math.max(0, found.length - 1));

  // The highlighted CLI's last lines show at the sidebar's foot (M.ORCH-T5127) while Find lists any.
  const highlighted = found[at]?.tabId;
  useEffect(() => {
    setHoveredCli(highlighted);
  }, [highlighted]);
  useEffect(
    () => () => {
      setHoveredCli(undefined);
    },
    [],
  );

  // Opened with a key already typed: the caret goes after it.
  useEffect(() => {
    const box = input.current;
    if (!box) return;
    box.focus();
    box.setSelectionRange(box.value.length, box.value.length);
  }, []);

  const bring = (cli: FoundCli | undefined) => {
    if (!cli) return;
    void focusTab(cli.tabId);
    onDone?.();
  };

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    const action = finderKeyAction(event.key, event.shiftKey, query, at, found.length, { ctrl: event.ctrlKey });
    if (action?.kind === "toTree") {
      // Tab into the tree (M.ORCH-T5130): its arrows and Enter take over.
      const tree = document.querySelector<HTMLElement>(".orch-sidebar-tree");
      if (tree) {
        event.preventDefault();
        onDone?.();
        // Once the modal has closed and given focus back.
        setTimeout(() => {
          tree.focus();
        }, 0);
      }
      return;
    }
    if (action?.kind === "answer") {
      event.preventDefault();
      const cli = found[action.index];
      if (cli?.status === "asking") void sendAnswer(cli, action.yes);
      return;
    }
    // Enter and the number keys are Find's own even when nothing is listed, so they never type into the box.
    if (action || event.key === "Enter" || (query === "" && /^[1-9]$/.test(event.key))) event.preventDefault();
    if (action?.kind === "move") setHighlight(action.to);
    if (action?.kind === "bring") bring(found[action.index]);
    if (action?.kind === "solo") {
      const cli = found[action.index];
      if (cli) {
        void focusMode(cli.tabId, cli.title);
        onDone?.();
      }
    }
  };

  return (
    <div className="orch-finder" role="search">
      <input
        ref={input}
        className="orch-finder__input"
        type="search"
        placeholder="Find a CLI by repo, person or ticket"
        aria-label="Find a CLI by repo, person, ticket or what it's doing"
        title="Filters: is:idle, is:busy, is:waiting, is:pinned, @person. Enter brings it forward, Shift+Enter alone; Ctrl+Y / Ctrl+N answer it; Tab moves into the tree"
        aria-controls="orch-finder-list"
        value={query}
        spellCheck={false}
        autoComplete="off"
        onChange={(event) => {
          setQuery(event.target.value);
          setHighlight(0);
        }}
        onKeyDown={onKeyDown}
      />
      <div className="orch-finder__heading" aria-live="polite">
        {findHeading(query, found, all)}
      </div>
      {found.length > 0 && (
        <ul id="orch-finder-list" className="orch-finder__list" role="listbox" aria-label="CLIs found">
          {found.slice(0, FIND_LIMIT).map((cli, i) => {
            const status = tabStatusOf(cli.status);
            return (
              <li key={cli.tabId} role="option" aria-selected={i === at}>
                <button
                  type="button"
                  className={`orch-finder__item${i === at ? " orch-finder__item--at" : ""}`}
                  title={cli.asking ?? undefined}
                  onMouseEnter={() => {
                    setHighlight(i);
                  }}
                  onClick={() => {
                    bring(cli);
                  }}
                >
                  <span className="orch-finder__key">{query === "" ? String(i + 1) : ""}</span>
                  {status ? <Badge kind={tabStatusKind(status)} /> : <span className="orch-finder__nostatus" />}
                  <span className="orch-finder__text">
                    <span className="orch-finder__title">{cli.title}</span>
                    <span className="orch-finder__person">{cli.person}</span>
                    {cli.asking && <span className="orch-finder__asking">{cli.asking}</span>}
                  </span>
                  <span className="orch-finder__meta">
                    <FoundWait tabId={cli.tabId} />
                    {tickets.has(cli.tabId) && (
                      <span className="orch-finder__ticket">{ticketChipText(tickets.get(cli.tabId) ?? "")}</span>
                    )}
                  </span>
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}

/** How long a Find result has waited (M.ORCH-T5130), warm past the warm-wait setting. */
function FoundWait({ tabId }: { readonly tabId: string }) {
  const waited = useWaitedMs(tabId);
  const warmMs = useCliPrefs().warmMinutes * 60_000;
  if (waited === undefined) return null;
  return <span className={waited >= warmMs ? "orch-wait orch-wait--warm" : "orch-wait"}>{waitLabel(waited)}</span>;
}
