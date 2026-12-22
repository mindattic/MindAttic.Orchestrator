import { isTrustedSender, secureWebPreferences, senderWindow, type MindAtticApp } from "@mindattic/electron-main";
import { BrowserWindow, ipcMain, screen, type IpcMainInvokeEvent } from "electron";
import { readSlideSettings } from "./slideSettings";
import {
  ARRANGE_CLOSE_CHANNEL,
  ARRANGE_DONE_CHANNEL,
  ARRANGE_INPUT_EVENT,
  ARRANGE_OPEN_CHANNEL,
  ARRANGE_PICKED_EVENT,
  ARRANGE_PICKER_TITLE,
  ARRANGE_READY_CHANNEL,
  ARRANGE_RELEASE_CHANNEL,
  ARRANGE_RESIZE_CHANNEL,
  ARRANGE_SESSION_EVENT,
  ARRANGE_WARM_CHANNEL,
  GRID_MAX,
  gridShapes,
  gridSizeOf,
  nearestShape,
  pagePoint,
  pickerAnchor,
  pickerBounds,
  pickerCap,
  pickerLayout,
  pickerLead,
  pickerRoom,
  pickerRoute,
  PICKER_ANIMATION_MS,
  shapesHull,
  type GridSize,
  type PickerSession,
  type Point,
  type Rect,
} from "../shared/arrangePicker";

// M.ORCH-T5216: the Arrange picker on its own layer. The sidebar's Arrange square asks for it; Main opens a frameless,
// transparent, always-on-top window owned by the sidebar, its first cell just below the square (M.ORCH-T5261), and grows it with the grid inside
// the screen's work area. A drag that starts on the square keeps the pointer in the sidebar until release, so Main reads the
// pointer and hands it to the picker; a press without a drag leaves the picker open and focused for a click or the keys.
// What it picks goes back to the sidebar, which arranges through cmd.cli.tile with its pins, as before.
// M.ORCH-T5378: the window is made hidden ahead of the press and kept, so a press only positions, shows and tells the page
// to grow out of the square; a close tells it to shrink back and hides the window once that has run.

/** How often a drag's pointer is read, about a frame. */
const DRAG_POLL_MS = 16;

interface OpenPicker {
  readonly id: number;
  readonly window: BrowserWindow;
  readonly parent: BrowserWindow;
  readonly anchor: Point;
  readonly work: Rect;
  readonly zoom: number;
  readonly cap: GridSize;
  readonly running: number;
  /** The window's bounds at the start of the session and the square's rect in the picker's own page pixels. */
  readonly bounds: Rect;
  readonly from: Rect;
  /** How far the window reaches above the panel, so it covers the square (M.ORCH-T5382). */
  readonly lead: number;
  /** Whether the sidebar still holds a drag's pointer: until its release, or a release before the picker painted. */
  dragging: boolean;
  poll: NodeJS.Timeout | undefined;
  readonly parentGone: () => void;
}

/** The picker window, made hidden ahead of a press; `ready` once its page listens for sessions. */
interface WarmPicker {
  readonly window: BrowserWindow;
  readonly parent: BrowserWindow;
  ready: boolean;
  pending: (() => void) | undefined;
  hide: NodeJS.Timeout | undefined;
}

const rectOf = (raw: unknown): Rect | undefined => {
  const o = typeof raw === "object" && raw !== null ? (raw as Record<string, unknown>) : undefined;
  const n = (v: unknown) => typeof v === "number" && Number.isFinite(v);
  return o && n(o.x) && n(o.y) && n(o.width) && n(o.height)
    ? { x: o.x as number, y: o.y as number, width: o.width as number, height: o.height as number }
    : undefined;
};

/**
 * Serves the picker's channels. <paramref name="focusLeft"/> runs when a click elsewhere closed it and focus went outside
 * SideBar, so the slide-in sidebar can slide away as it would have without the picker.
 */
export function installArrangePicker(app: MindAtticApp, focusLeft: () => void): void {
  let open: OpenPicker | undefined;
  let warm: WarmPicker | undefined;
  let sessions = 0;

  const stopPoll = (picker: OpenPicker) => {
    if (picker.poll) clearInterval(picker.poll);
    picker.poll = undefined;
  };

  const sendPoint = (picker: OpenPicker) => {
    if (picker.window.isDestroyed()) return;
    const point = pagePoint(screen.getCursorScreenPoint(), picker.window.getContentBounds(), picker.zoom);
    picker.window.webContents.send(ARRANGE_INPUT_EVENT, { kind: "point", x: point.x, y: point.y });
  };

  const finish = (size: GridSize | null, notify = true) => {
    const picker = open;
    if (!picker) return;
    open = undefined;
    stopPoll(picker);
    picker.parent.off("hide", picker.parentGone);
    picker.parent.off("closed", picker.parentGone);
    if (!picker.parent.isDestroyed()) {
      // Focus goes back to the sidebar when the picker had it or a pick was made, so its own blur rule still decides.
      if (size || (!picker.window.isDestroyed() && picker.window.isFocused())) picker.parent.focus();
      if (notify) picker.parent.webContents.send(ARRANGE_PICKED_EVENT, size);
    }
    const window = picker.window;
    if (!window.isDestroyed()) {
      window.setIgnoreMouseEvents(true);
      const close: PickerSession = { kind: "close" };
      window.webContents.send(ARRANGE_SESSION_EVENT, close);
      if (warm?.window === window) {
        clearTimeout(warm.hide);
        warm.hide = setTimeout(() => {
          if (!open && !window.isDestroyed()) window.hide();
        }, PICKER_ANIMATION_MS + 30);
      }
    }
  };

  const present = (picker: OpenPicker) => {
    const { window } = picker;
    if (window.isDestroyed()) return;
    if (warm?.window === window) clearTimeout(warm.hide);
    window.webContents.setZoomFactor(picker.zoom);
    window.setBounds(picker.bounds);
    window.setIgnoreMouseEvents(false);
    const session: PickerSession = {
      kind: "open",
      id: picker.id,
      params: { running: picker.running, cap: picker.cap, dragging: picker.dragging },
      from: picker.from,
      lead: picker.lead,
    };
    window.webContents.send(ARRANGE_SESSION_EVENT, session);
    if (picker.dragging) {
      window.showInactive();
      picker.poll = setInterval(() => {
        sendPoint(picker);
      }, DRAG_POLL_MS);
    } else {
      window.show();
      window.focus();
    }
  };

  const ensureWindow = (parent: BrowserWindow): WarmPicker => {
    if (warm && !warm.window.isDestroyed() && warm.parent === parent) return warm;
    if (warm && !warm.window.isDestroyed()) warm.window.destroy();
    const window = new BrowserWindow({
      width: 1,
      height: 1,
      parent,
      title: ARRANGE_PICKER_TITLE,
      show: false,
      frame: false,
      transparent: true,
      resizable: false,
      movable: false,
      minimizable: false,
      maximizable: false,
      fullscreenable: false,
      skipTaskbar: true,
      hasShadow: false,
      alwaysOnTop: true,
      backgroundColor: "#00000000",
      webPreferences: { ...secureWebPreferences(app.options.preload), zoomFactor: parent.webContents.getZoomFactor() },
    });
    // Above the sidebar ("pop-up-menu") and the cover ("floating").
    window.setAlwaysOnTop(true, "screen-saver");
    window.on("page-title-updated", (e) => {
      e.preventDefault();
    });
    const made: WarmPicker = { window, parent, ready: false, pending: undefined, hide: undefined };
    warm = made;
    // A click anywhere else cancels; one on the sidebar leaves focus there, anywhere else lets the sidebar slide away.
    window.on("blur", () => {
      const picker = open;
      if (picker?.window !== window) return;
      setTimeout(() => {
        if (open !== picker) return;
        const focused = BrowserWindow.getFocusedWindow();
        finish(null);
        if (focused !== parent) focusLeft();
      }, 30);
    });
    window.webContents.on("render-process-gone", () => {
      if (open?.window === window) finish(null);
      if (!window.isDestroyed()) window.destroy();
    });
    window.on("closed", () => {
      if (warm === made) warm = undefined;
      if (open?.window === window) finish(null);
    });
    const url = new URL(app.rendererUrl);
    url.hash = pickerRoute({ running: 0, cap: GRID_MAX, dragging: false });
    void window.loadURL(url.toString());
    return made;
  };

  const fromPicker = (event: IpcMainInvokeEvent) =>
    isTrustedSender(event, app.origin) && event.sender === open?.window.webContents;
  const fromParent = (event: IpcMainInvokeEvent) =>
    isTrustedSender(event, app.origin) && event.sender === open?.parent.webContents;

  ipcMain.handle(ARRANGE_OPEN_CHANNEL, (event, raw: unknown) => {
    const parent = senderWindow(event, app.origin);
    const asked = typeof raw === "object" && raw !== null ? (raw as Record<string, unknown>) : {};
    const square = rectOf(asked.anchor);
    if (!square) return;
    // The press replaces a session still open: the sidebar already shows the new one open, so it isn't told this one ended.
    finish(null, false);
    const running = typeof asked.running === "number" && asked.running >= 0 ? Math.trunc(asked.running) : 0;
    const zoom = parent.webContents.getZoomFactor();
    const content = parent.getContentBounds();
    const anchor = pickerAnchor(content, square, zoom);
    const display = screen.getDisplayNearestPoint({ x: Math.round(anchor.x), y: Math.round(anchor.y) });
    const work = pickerRoom(display.bounds, display.workArea, readSlideSettings().side);
    const lead = pickerLead(square);
    const cap = pickerCap(anchor, work, zoom, gridSizeOf(asked.room) ?? GRID_MAX, lead);
    // Sized for the shape the page starts on, the nearest to one cell (M.ORCH-T5537).
    const shapes = gridShapes(running, cap);
    const first = pickerLayout(nearestShape(shapes, { cols: 1, rows: 1 }), shapesHull(shapes));
    const bounds = pickerBounds(anchor, first, zoom, work, lead);
    const host = ensureWindow(parent);
    const window = host.window;
    const parentGone = () => {
      finish(null);
    };
    sessions += 1;
    const picker: OpenPicker = {
      id: sessions,
      window,
      parent,
      anchor,
      work,
      zoom,
      cap,
      running,
      bounds,
      from: {
        x: (content.x + square.x * zoom - bounds.x) / zoom,
        y: (content.y + square.y * zoom - bounds.y) / zoom,
        width: square.width,
        height: square.height,
      },
      lead,
      dragging: asked.dragging === true,
      poll: undefined,
      parentGone,
    };
    open = picker;
    // The sidebar hidden (slid away, the tray) or closed takes the picker with it.
    parent.once("hide", parentGone);
    parent.once("closed", parentGone);
    if (host.ready) present(picker);
    else
      host.pending = () => {
        if (open === picker) present(picker);
      };
  });

  ipcMain.handle(ARRANGE_WARM_CHANNEL, (event) => {
    ensureWindow(senderWindow(event, app.origin));
  });

  ipcMain.handle(ARRANGE_READY_CHANNEL, (event) => {
    if (!warm || !isTrustedSender(event, app.origin) || event.sender !== warm.window.webContents) return;
    warm.ready = true;
    const pending = warm.pending;
    warm.pending = undefined;
    pending?.();
  });

  ipcMain.handle(ARRANGE_RELEASE_CHANNEL, (event) => {
    if (!fromParent(event) || !open) return;
    const picker = open;
    if (!picker.dragging) return;
    picker.dragging = false;
    // Let go before the picker painted: it opens as if pressed, focused, when it is ready.
    if (!picker.poll) return;
    stopPoll(picker);
    sendPoint(picker);
    picker.window.webContents.send(ARRANGE_INPUT_EVENT, { kind: "release" });
    // Left open (a press without a drag), it takes the keyboard and a click elsewhere closes it.
    picker.window.focus();
  });

  ipcMain.handle(ARRANGE_CLOSE_CHANNEL, (event) => {
    if (fromParent(event)) finish(null);
  });

  ipcMain.handle(ARRANGE_RESIZE_CHANNEL, (event, session: unknown, raw: unknown) => {
    if (!fromPicker(event) || !open || session !== open.id) return;
    const size = rectOf({ x: 0, y: 0, ...(typeof raw === "object" && raw !== null ? raw : {}) });
    if (!size || size.width <= 0 || size.height <= 0) return;
    open.window.setBounds(pickerBounds(open.anchor, size, open.zoom, open.work, open.lead));
  });

  ipcMain.handle(ARRANGE_DONE_CHANNEL, (event, session: unknown, raw: unknown) => {
    if (!fromPicker(event) || !open || session !== open.id) return;
    finish(gridSizeOf(raw, open.cap) ?? null);
  });
}
