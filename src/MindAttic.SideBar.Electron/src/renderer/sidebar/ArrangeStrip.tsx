import { toast } from "@mindattic/electron-react";
import { Tooltip } from "../tooltips/Tooltip";
import { useEffect, useRef, useState } from "react";
import { providerChoices } from "../app/providers";
import { OPEN_PROJECT_PROVIDER } from "../dialogs/openProject";
import { host } from "../host";
import { orchestratorNative } from "../native";
import { terminalTabsOf } from "./LoginMenu";
import { gridShapes, nearestShape } from "../../shared/arrangePicker";
import { arrangeOrder, type GridSize } from "./arrange";
import "./arrangeGrid.css";
import { cliPrefs, useCliPrefs, withPins } from "./cliPrefs";
import {
  LAST_GRID_KEY,
  LAYOUTS_KEY,
  layoutFrom,
  layoutsOf,
  planRestore,
  runningClis,
  withLayout,
  type SavedLayout,
} from "./layouts";
import { windowShownOf } from "./sidebarNodes";

/**
 * The sidebar's Arrange (M.ORCH-T5118), now just its square in the top bar beside Find and the cog (M.ORCH-T5237): a table-size
 * picker (M.ORCH-T5132, on its own layer since M.ORCH-T5216) whose pick lays this machine's CLI windows out in that many
 * columns and rows over the screen being worked on (cmd.cli.tile with cols and rows; UiHost works the cells out from the
 * screen's resolution), the open ones first; each stays its own window and process. Pinned CLIs (M.ORCH-T5144) are left out
 * and passed as pinned, so their windows stay put and the grid fills the screen they leave free. The picker only offers shapes with
 * one cell for each unpinned CLI (M.ORCH-T5537), none with windows smaller than they can go in the width a pinned sidebar leaves
 * (cmd.cli.room, M.ORCH-T5538).
 */
export function ArrangeSquare() {
  const machines = host.useHostState("sidebar")?.machines;
  const tabs = host.useHostState("tabs");
  const tile = host.useHostCall("cmd.cli.tile");
  const tabIds = terminalTabsOf(machines);
  const askRoom = host.useHostCall("cmd.cli.room").call;
  /** The largest grid the screen has room for now; undefined when UiHost doesn't say (it still holds what it lays out to it). */
  const room = async (): Promise<GridSize | undefined> =>
    await askRoom({ pinned: [...cliPrefs().pinned] });
  const { pinned: pins } = useCliPrefs();
  const placeable = tabIds.filter((id) => !pins.has(id)).length;
  /** `quiet`: a re-arrange SideBar does itself (the pin, M.ORCH-T5304) says nothing when there's nothing to place. */
  const arrange = async (cols: number, rows: number, quiet = false) => {
    const { pinned } = cliPrefs();
    const order = arrangeOrder(
      tabIds.filter((id) => !pinned.has(id)),
      (id) => windowShownOf(tabs, id),
    );
    // Every unpinned CLI goes, in order: UiHost lays the first cols x rows out (shrinking the grid when they don't fill it) and
    // closes the rest's windows (M.ORCH-T5305).
    if (order.length === 0) {
      if (quiet) return;
      toast({
        kind: "info",
        title: "Arrange",
        message: tabIds.length === 0 ? "No CLI is running on this machine yet." : "Every CLI here is pinned.",
      });
      return;
    }
    remember(LAST_GRID_KEY, JSON.stringify({ cols, rows }));
    const placed = await tile.call(withPins({ tabIds: order, cols, rows }, pinned));
    if (!quiet && (typeof placed !== "number" || placed === 0))
      toast({ kind: "warning", title: "Arrange", message: "No CLI window could be placed; the log says why." });
  };
  // M.ORCH-T5304: pinning or unpinning moves where arrangements start; the last grid picked is laid out again from there,
  // as the nearest shape that fits the CLIs there are now (M.ORCH-T5537).
  const latest = useRef(arrange);
  const latestRoom = useRef(room);
  const latestTabs = useRef(tabIds);
  useEffect(() => {
    latest.current = arrange;
    latestRoom.current = room;
    latestTabs.current = tabIds;
  });
  useEffect(() => {
    const again = async () => {
      const grid = lastGrid();
      if (!grid) return;
      const most = await latestRoom.current();
      const { pinned } = cliPrefs();
      const count = latestTabs.current.filter((id) => !pinned.has(id)).length;
      const shape = nearestShape(gridShapes(count, most), grid);
      void latest.current(shape.cols, shape.rows, true);
    };
    const rearrange = () => void again();
    globalThis.addEventListener(REARRANGE_EVENT, rearrange);
    return () => {
      globalThis.removeEventListener(REARRANGE_EVENT, rearrange);
    };
  }, []);
  return (
    <ArrangeButton
      running={tabIds.length}
      placeable={placeable}
      room={room}
      onPick={(size) => void arrange(size.cols, size.rows)}
    />
  );
}

/**
 * The Arrange square (M.ORCH-T5216): one square in the sidebar that opens the table-size picker on its own layer, over
 * everything and outside the sidebar (Main's window, ArrangePicker.tsx), for the
 * <paramref name="placeable"/> unpinned CLIs. Pressing it and dragging grows the grid with the
 * pointer and the release applies; a press without a drag, or Enter or Space, leaves the picker open for a click or the
 * arrows. Escape here, while the picker is open, closes it.
 */
function ArrangeButton({
  running,
  placeable,
  room,
  onPick,
}: {
  running: number;
  placeable: number;
  room: () => Promise<GridSize | undefined>;
  onPick: (size: GridSize) => void;
}) {
  // Read once: each call makes a new object, which would subscribe again on every render.
  const [native] = useState(orchestratorNative);
  const [open, setOpen] = useState(false);
  const square = useRef<HTMLSpanElement>(null);
  const pick = useRef(onPick);
  useEffect(() => {
    pick.current = onPick;
  });
  useEffect(
    () =>
      native?.onArrangePicked?.((size) => {
        setOpen(false);
        if (size) pick.current(size);
      }),
    [native],
  );
  useEffect(() => {
    void native?.warmArrangePicker?.();
  }, [native]);
  useEffect(() => {
    if (!open) return;
    const key = (e: globalThis.KeyboardEvent) => {
      if (e.key !== "Escape") return;
      e.preventDefault();
      void native?.closeArrangePicker?.();
    };
    globalThis.addEventListener("keydown", key);
    return () => {
      globalThis.removeEventListener("keydown", key);
    };
  }, [open, native]);

  if (!native?.openArrangePicker) return null;
  const disabled = placeable === 0;
  const openPicker = async (dragging: boolean) => {
    const rect = square.current?.getBoundingClientRect();
    if (!rect || !native.openArrangePicker) return;
    setOpen(true);
    // The room is asked for on each press, so a pin or a moved window counts at once; a release that comes first opens the picker
    // as a press without a drag does.
    const press = { asked: false, released: false };
    if (dragging) {
      const release = () => {
        globalThis.removeEventListener("pointerup", release);
        globalThis.removeEventListener("pointercancel", release);
        press.released = true;
        if (press.asked) void native.releaseArrangePicker?.();
      };
      globalThis.addEventListener("pointerup", release);
      globalThis.addEventListener("pointercancel", release);
    }
    const most = await room();
    press.asked = true;
    void native.openArrangePicker({
      anchor: { x: rect.left, y: rect.top, width: rect.width, height: rect.height },
      running: placeable,
      dragging: dragging && !press.released,
      ...(most ? { room: most } : {}),
    });
  };
  return (
    <Tooltip content={running === 0 ? "No CLI running" : disabled ? "Every CLI here is pinned" : "Arrange: press and drag to pick a grid"}>
      <button
        type="button"
        className="orch-arrange__open orch-topbar__button"
        aria-label="Pick a grid to arrange CLI windows"
        aria-haspopup="grid"
        aria-expanded={open}
        disabled={disabled}
        onPointerDown={(e) => {
          if (e.button !== 0) return;
          e.preventDefault();
          void openPicker(true);
        }}
        onClick={(e) => {
          // A pointer's press opened it already; Enter and Space click with no pointer (detail 0).
          if (e.detail === 0) void openPicker(false);
        }}
      >
        <span ref={square} className="orch-arrange__square" aria-hidden="true" />
      </button>
    </Tooltip>
  );
}

/** Fired on the window to lay the last grid picked out again (the pin moved where arrangements start, M.ORCH-T5304). */
export const REARRANGE_EVENT = "orch-rearrange";

/** The grid last arranged with, or undefined before any pick. */
function lastGrid(): { cols: number; rows: number } | undefined {
  try {
    const raw: unknown = JSON.parse(recall(LAST_GRID_KEY) ?? "null");
    const o = raw as { cols?: unknown; rows?: unknown } | null;
    return typeof o?.cols === "number" && typeof o.rows === "number" ? { cols: o.cols, rows: o.rows } : undefined;
  } catch {
    return undefined;
  }
}

/** Reads localStorage, or null where there is none. */
function recall(key: string): string | null {
  try {
    return globalThis.localStorage.getItem(key);
  } catch {
    return null;
  }
}

/** Writes localStorage; nothing where there is none. */
function remember(key: string, value: string): void {
  try {
    globalThis.localStorage.setItem(key, value);
  } catch {
    // No storage: the layout lasts until SideBar closes.
  }
}

/** How long a restore waits for the CLIs it started to show up before arranging what it has. */
const RESTORE_WAIT_MS = 20_000;

/**
 * Saved layouts (M.ORCH-T5124): Save keeps the CLIs whose windows are open, each as its person and repo, in the grid last
 * arranged with; a layout's button reuses those running, starts the missing ones as + Add would, waits for them, then arranges
 * them all in the saved order. × forgets a layout.
 */
export function SavedLayouts() {
  const machines = host.useHostState("sidebar")?.machines;
  const tabs = host.useHostState("tabs");
  const tile = host.useHostCall("cmd.cli.tile");
  const open = host.useHostCall("cmd.project.open");
  const [layouts, setLayouts] = useState<SavedLayout[]>(() => layoutsOf(recall(LAYOUTS_KEY)));
  const [busy, setBusy] = useState<string | undefined>(undefined);
  const running = runningClis(machines, tabs);
  const latest = useRef(running);
  useEffect(() => {
    latest.current = running;
  });

  const keep = (next: SavedLayout[]) => {
    setLayouts(next);
    remember(LAYOUTS_KEY, JSON.stringify(next));
  };

  const save = () => {
    const grid = lastGrid();
    const layout = layoutFrom(running, grid);
    if (!layout) {
      toast({
        kind: "info",
        title: "Layouts",
        message: "Open a CLI first; a layout keeps the CLIs whose windows are open.",
      });
      return;
    }
    keep(withLayout(layouts, layout));
    toast({
      kind: "success",
      title: "Layout saved",
      message: `${layout.name}, ${String(layout.cols)}x${String(layout.rows)}`,
    });
  };

  const restore = async (layout: SavedLayout) => {
    if (busy) return;
    setBusy(layout.name);
    try {
      const kind = providerChoices()?.default ?? OPEN_PROJECT_PROVIDER;
      for (const cli of planRestore(layout, latest.current).start) {
        if ((await open.call({ login: cli.login, repo: cli.repo, kind })) === false)
          toast({
            kind: "warning",
            title: "Layouts",
            message: `${cli.repo} didn't start for ${cli.login}; the log says why.`,
          });
      }
      // The started CLIs reach the tree a moment later: wait until every one is matched, or give up and arrange what's there.
      const until = Date.now() + RESTORE_WAIT_MS;
      let plan = planRestore(layout, latest.current);
      while (plan.start.length > 0 && Date.now() < until) {
        await new Promise((resolve) => setTimeout(resolve, 500));
        plan = planRestore(layout, latest.current);
      }
      const tabIds = plan.tabIds.filter((id): id is string => id !== undefined);
      if (tabIds.length === 0) {
        toast({ kind: "warning", title: "Layouts", message: "None of its CLIs is running; the log says why." });
        return;
      }
      // Pinned windows stay where they are and the grid fills the area left (M.ORCH-T5144), as the square's arrange does; a
      // restore laid its grid over them (bughunt M.ORCH-T5465).
      const { pinned } = cliPrefs();
      await tile.call(withPins({ tabIds: tabIds.filter((id) => !pinned.has(id)), cols: layout.cols, rows: layout.rows }, pinned));
    } finally {
      setBusy(undefined);
    }
  };

  return (
    <div className="orch-layouts" role="toolbar" aria-label="Saved layouts">
      <span className="orch-arrange__label">Layouts</span>
      <Tooltip content="Save the CLIs whose windows are open, in the grid last arranged with">
        <button type="button" className="orch-layouts__save" onClick={save} disabled={running.length === 0}>
          Save
        </button>
      </Tooltip>
      {layouts.map((layout) => (
        <span key={layout.name} className="orch-layouts__chip">
          <Tooltip
            content={`${String(layout.cols)}x${String(layout.rows)}: ${layout.clis.map((c) => `${c.repo} (${c.login.split("@")[0] ?? c.login})`).join(", ")}`}
          >
            <button
              type="button"
              className="orch-layouts__open"
              disabled={busy !== undefined}
              aria-busy={busy === layout.name}
              onClick={() => void restore(layout)}
            >
              {busy === layout.name ? "Opening…" : layout.name}
            </button>
          </Tooltip>
          <button
            type="button"
            className="orch-layouts__forget"
            aria-label={`Forget the layout ${layout.name}`}
            onClick={() => {
              keep(layouts.filter((l) => l.name !== layout.name));
            }}
          >
            <span className="ma-icon" aria-hidden="true">
              {"\uE8BB"}
            </span>
          </button>
        </span>
      ))}
    </div>
  );
}
