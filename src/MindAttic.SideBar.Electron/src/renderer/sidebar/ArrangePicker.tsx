import { KitProvider } from "@mindattic/electron-react";
import { useEffect, useRef, useState, type CSSProperties, type KeyboardEvent } from "react";
import { createRoot } from "react-dom/client";
import {
  ARRANGE_PICKER_TITLE,
  cellAt,
  gridShapes,
  lastRowOf,
  nearestShape,
  pickerLayout,
  PICKER_CELL,
  PICKER_PAD,
  shapesHull,
  type GridSize,
  type PickerParams,
  type PickerSession,
  type Rect,
} from "../../shared/arrangePicker";
import { electronNative } from "../native";
import { gridLabel, gridStep } from "./arrange";
import "./arrangeGrid.css";

/** The page's class on <html>: the window is transparent around the panel. */
const PAGE_CLASS = "orch-arrange-picker-page";

/** Renders the picker alone in Main's picker window (M.ORCH-T5216); no Bridge, no app shell. */
export function mountArrangePicker(root: Element | string = "#root"): void {
  document.title = ARRANGE_PICKER_TITLE;
  document.documentElement.classList.add(PAGE_CLASS);
  const element = typeof root === "string" ? document.querySelector(root) : root;
  if (!element) return;
  createRoot(element).render(
    <KitProvider>
      <ArrangePickerHost />
    </KitProvider>,
  );
}

/** A session Main opened in this window: its params, the Arrange square's rect in page pixels, and Main's number for it, new each time (M.ORCH-T5384). */
interface OpenSession {
  readonly id: number;
  readonly params: PickerParams;
  readonly from: Rect;
  readonly lead: number;
}

/**
 * The picker window is made hidden ahead of a press and kept (M.ORCH-T5378), so this page is already running when the press
 * comes. Main sends each session in; the picker is mounted fresh for it, starts collapsed into the Arrange square and grows
 * out, and a close sends it back into the square. Between sessions it sits collapsed and see-through.
 */
function ArrangePickerHost() {
  const [native] = useState(() => electronNative());
  const [session, setSession] = useState<OpenSession>();
  const [closing, setClosing] = useState(false);
  useEffect(() => {
    const stop = native?.onArrangePickerSession?.((next: PickerSession) => {
      if (next.kind === "close") {
        setClosing(true);
        return;
      }
      setClosing(false);
      setSession({ id: next.id, params: next.params, from: next.from, lead: next.lead });
    });
    void native?.arrangePickerReady?.();
    return stop;
  }, [native]);
  if (!session) return null;
  return <ArrangePicker key={session.id} session={session.id} {...session.params} from={session.from} lead={session.lead} closing={closing} />;
}

const same = (a: GridSize | undefined, b: GridSize | undefined) => a?.cols === b?.cols && a?.rows === b?.rows;

/**
 * The table-size picker on its own layer (M.ORCH-T5132, M.ORCH-T5216). It only picks shapes with exactly one cell for each CLI
 * it places (M.ORCH-T5537, gridShapes): the highlight snaps to the one nearest the pointer, and the cells grow with it, always
 * one column and one row past, as far as any shape reaches within the cap Main worked out from the screen. The label under the cells follows the pointer's column. A drag from the sidebar's square comes in from
 * Main and its release applies what is under the pointer (nothing outside the cells); otherwise a click applies. The arrows
 * step between the shapes, Home and End jump to the narrowest and the widest, Enter or Space applies, Escape cancels.
 */
function ArrangePicker({
  running,
  cap,
  dragging,
  session,
  from,
  lead,
  closing,
}: PickerParams & { readonly session: number; readonly from: Rect; readonly lead: number; readonly closing: boolean }) {
  const [native] = useState(() => electronNative());
  const shapes = gridShapes(running, cap);
  const [pointer, setPointer] = useState<GridSize>({ cols: 1, rows: 1 });
  const [selection, setSelection] = useState<GridSize>(() => nearestShape(shapes, { cols: 1, rows: 1 }));
  const grid = useRef<HTMLDivElement>(null);
  const under = useRef<GridSize | undefined>(selection);
  const moved = useRef(false);
  const finished = useRef(false);
  const [grown, setGrown] = useState(false);
  const layout = pickerLayout(selection, shapesHull(shapes), pointer);
  const placed = Math.min(running, selection.cols * selection.rows);
  const lastRow = lastRowOf(selection, placed);

  const done = (size: GridSize | null) => {
    if (finished.current) return;
    finished.current = true;
    void native?.arrangePickerDone?.(session, size);
  };
  const pointAt = (x: number, y: number) => {
    const cell = cellAt({ x, y: y - lead }, cap);
    const size = cell && nearestShape(shapes, cell);
    under.current = size;
    if (!cell || !size) return;
    if (cell.cols !== 1 || cell.rows !== 1) moved.current = true;
    setPointer((current) => (same(current, cell) ? current : cell));
    setSelection((current) => (same(current, size) ? current : size));
  };
  const latest = useRef({ pointAt, done });
  useEffect(() => {
    latest.current = { pointAt, done };
  });

  // Painted collapsed into the square first, then let go on the next frame so the transition has a start to run from.
  useEffect(() => {
    const frame = requestAnimationFrame(() => {
      setGrown(true);
    });
    return () => {
      cancelAnimationFrame(frame);
    };
  }, []);

  useEffect(() => {
    void native?.resizeArrangePicker?.(session, { width: layout.width, height: layout.height });
  }, [native, session, layout.width, layout.height]);

  // A drag that began on the sidebar's square: Main reads the pointer; the release applies once the pointer has moved off
  // the first cell, and a press without a drag leaves the picker open for a click.
  useEffect(() => {
    if (!dragging) return;
    return native?.onArrangePickerInput?.((input) => {
      if (input.kind === "point") latest.current.pointAt(input.x, input.y);
      else if (moved.current) latest.current.done(under.current ?? null);
    });
  }, [native, dragging]);

  // The window's transparent top covers the Arrange square: a press there, outside the panel, cancels as it did on the square.
  useEffect(() => {
    const outside = (e: PointerEvent) => {
      if (!(e.target instanceof Element) || !e.target.closest(".orch-arrange-picker")) latest.current.done(null);
    };
    document.addEventListener("pointerdown", outside);
    return () => {
      document.removeEventListener("pointerdown", outside);
    };
  }, []);

  useEffect(() => {
    const focus = () => grid.current?.focus();
    focus();
    globalThis.addEventListener("focus", focus);
    return () => {
      globalThis.removeEventListener("focus", focus);
    };
  }, []);

  const label = gridLabel(selection, running);
  const cellId = (col: number, row: number) => `orch-arrange-cell-${String(col)}-${String(row)}`;
  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    if (e.key === "Escape") {
      e.preventDefault();
      done(null);
      return;
    }
    if (e.key === "Enter" || e.key === " ") {
      e.preventDefault();
      done(selection);
      return;
    }
    const next = gridStep(shapes, selection, e.key);
    if (!next) return;
    e.preventDefault();
    moved.current = true;
    under.current = next;
    setPointer(next);
    setSelection(next);
  };

  // The collapsed state is a transform from the panel's own top-left onto the square (the window reaches up over it by
  // `lead`), scaled from the panel's size now, so a close from a grown grid shrinks into the square too.
  return (
    <div
      className={grown && !closing ? "orch-arrange-picker orch-arrange-picker--open" : "orch-arrange-picker"}
      style={
        {
          width: layout.width,
          height: layout.height,
          marginTop: lead,
          "--arrange-from-x": `${String(Math.max(0, from.x))}px`,
          "--arrange-from-y": `${String(Math.max(-lead, from.y - lead))}px`,
          "--arrange-from-sx": from.width / layout.width,
          "--arrange-from-sy": from.height / layout.height,
        } as CSSProperties
      }
      onPointerMove={(e) => {
        pointAt(e.clientX, e.clientY);
      }}
      onPointerUp={(e) => {
        if (e.button !== 0) return;
        const cell = cellAt({ x: e.clientX, y: e.clientY - lead }, cap);
        if (cell) done(nearestShape(shapes, cell));
      }}
    >
      <div
        ref={grid}
        className="orch-arrange-grid__cells"
        role="grid"
        aria-multiselectable="true"
        tabIndex={0}
        aria-label={`${ARRANGE_PICKER_TITLE}: ${label}`}
        aria-activedescendant={cellId(lastRow - 1, selection.rows - 1)}
        style={{
          left: PICKER_PAD,
          top: PICKER_PAD,
          gridTemplateColumns: `repeat(${String(layout.visible.cols)}, ${String(PICKER_CELL)}px)`,
        }}
        onKeyDown={onKeyDown}
      >
        {Array.from({ length: layout.visible.rows }, (_, row) => (
          <div key={row} role="row" className="orch-arrange-grid__row">
            {Array.from({ length: layout.visible.cols }, (_, col) => (
              <div
                key={col}
                id={cellId(col, row)}
                role="gridcell"
                aria-label={`Column ${String(col + 1)}, row ${String(row + 1)}`}
                aria-selected={row < selection.rows - 1 ? col < selection.cols : row === selection.rows - 1 && col < lastRow}
                className={
                  col === lastRow - 1 && row === selection.rows - 1
                    ? "orch-arrange-grid__cell orch-arrange-grid__cell--active"
                    : "orch-arrange-grid__cell"
                }
              />
            ))}
          </div>
        ))}
      </div>
      <span
        className="orch-arrange-grid__label"
        style={{ left: layout.label.x, top: layout.label.y }}
        aria-hidden="true"
      >
        {label}
      </span>
    </div>
  );
}
