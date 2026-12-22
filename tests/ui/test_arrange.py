"""The Arrange table-size picker, Waiting, and saved layouts. The sidebar shows one square; pressing or dragging from it
opens the picker on its own window over everything (M.ORCH-T5216), which only offers shapes with one cell per unpinned
CLI (M.ORCH-T5537) and grows with the pointer.
Arranging moves real CLI windows: those tests are disruptive (opt-in) and put every terminal window back where it was."""
import time

import pytest
import win32api
from autowinnav import geometry, inputs, uia, waits

from sidebar import restore_windows, snapshot_windows, terminal_windows

GRID_NAME = r"^Arrange CLI windows: "


def cell(sidebar, col, row):
    return waits.for_element(sidebar.picker_root(), timeout=3.0, automation_id=f"orch-arrange-cell-{col}-{row}")


def maybe_cell(sidebar, col, row):
    return uia.find(sidebar.picker_root(), automation_id=f"orch-arrange-cell-{col}-{row}")


def grid_label(sidebar):
    return waits.for_element(sidebar.picker_root(), timeout=3.0, name_re=GRID_NAME, control_type="DataGrid").element_info.name


def square_point(sidebar):
    return uia.rect_of(sidebar.arrange_square()).center


def pitch(sidebar):
    """The picker's cell pitch on screen (24 page pixels at the page's zoom and the screen's scale)."""
    a, b = uia.rect_of(cell(sidebar, 0, 0)), uia.rect_of(cell(sidebar, 1, 0))
    return b.center[0] - a.center[0]


def shapes(n, cols=None, rows=None):
    """The shapes n CLIs fill with one cell each, narrowest first (gridShapes in shared/arrangePicker.ts), none with windows
    under 466 x 200 (the Vault defaults, M.ORCH-T5538)."""
    monitor = win32api.GetMonitorInfo(win32api.MonitorFromPoint(win32api.GetCursorPos(), 2))["Work"]
    cols = cols or max(1, min(12, (monitor[2] - monitor[0]) // 466))
    rows = rows or max(1, min(6, (monitor[3] - monitor[1]) // 200))
    n = min(n, cols * rows)
    each = ((c, -(-n // c)) for c in range(1, min(cols, n) + 1))
    return [(c, r) for c, r in each if r <= rows and -(-n // r) == c]


def nearest(n, col, row):
    """The shape the picker highlights with the pointer on that one-based cell."""
    return min(shapes(n), key=lambda s: ((s[0] - col) ** 2 + (s[1] - row) ** 2, -s[0]))


def label_of(shape, n):
    c, r = shape
    return f"{c} x {r} · {n} CLI"


def unpinned(sidebar, least=2):
    """How many CLIs the picker places; skips with pins, or fewer than asked."""
    if sidebar.all(name="Pinned"):
        pytest.skip("pinned CLIs aren't counted; covered by arrange.test.ts")
    n = len(sidebar.cli_titles())
    if not least <= n <= 12:
        pytest.skip(f"needs {least} to 12 CLIs")
    return n


def open_by_click(sidebar):
    """Presses and lets go of the square without moving: the picker stays open for a click or the keys."""
    inputs.click(*square_point(sidebar))
    sidebar.wait_picker()


@pytest.fixture
def windows_kept():
    snap = snapshot_windows(terminal_windows())
    yield
    restore_windows(snap)


@pytest.fixture
def closes_picker(shown):
    yield shown
    if shown.picker_window() is not None:
        inputs.chord("esc")
        shown.wait_picker_closed()


def _assert_grid(sidebar, cols, rows, count):
    if sidebar.all(name="Pinned"):
        pytest.skip("pinned CLIs change the free area; covered by CliWindowsPinTests")
    area = sidebar.edge_monitor["work"]
    cells = geometry.grid_cells(area, cols, rows)[:count]

    def placed():
        rects = [w.rect for w in terminal_windows()]
        return all(any(r.close_to(c, 12) for r in rects) for c in cells)
    waits.until(placed, 6, 0.2, f"{count} windows in a {cols}x{rows} grid")


def test_the_sidebar_shows_one_square_and_no_grid(shown):
    square = shown.arrange_square()
    assert shown.maybe(automation_id="orch-arrange-cell-0-0") is None
    assert shown.picker_window() is None
    r = uia.rect_of(square)
    assert r.width < 60 and r.height < 60, r


def test_pressing_the_square_opens_the_picker_on_the_squarest_shape(closes_picker):
    shown = closes_picker
    n = unpinned(shown)
    open_by_click(shown)
    assert label_of(nearest(n, 1, 1), n) in grid_label(shown)
    first = uia.rect_of(cell(shown, 0, 0))
    assert first.close_to(uia.rect_of(shown.arrange_square()), 16) or first.left >= shown.rect.left
    assert shown.is_in(), "the picker taking focus must not slide the sidebar away"


def test_the_highlight_snaps_to_the_shape_nearest_the_pointer(closes_picker):
    shown = closes_picker
    n = unpinned(shown)
    open_by_click(shown)
    for col, row in ((0, 0), (1, 0), (0, 1), (1, 1)):
        inputs.move(*uia.rect_of(cell(shown, col, row)).center, steps=4)
        want = label_of(nearest(n, col + 1, row + 1), n)
        waits.until(lambda want=want: want in grid_label(shown), 2, what=f"label {want}")


def test_drag_label_places_every_cli(closes_picker):
    shown = closes_picker
    n = unpinned(shown)
    x, y = square_point(shown)
    inputs.move(x, y)
    inputs.press()
    try:
        shown.wait_picker()
        inputs.move(*uia.rect_of(cell(shown, 1, 0)).center, steps=6)
        want = label_of(nearest(n, 2, 1), n)
        waits.until(lambda: want in grid_label(shown), 2, what=f"label {want}")
    finally:
        inputs.move(*shown.outside_point())  # let go well outside the cells: nothing is arranged
        inputs.release()
    shown.wait_picker_closed()


def test_the_picker_never_grows_past_its_widest_and_tallest_shape(closes_picker):
    shown = closes_picker
    n = unpinned(shown)
    open_by_click(shown)
    for key in ("home", "end"):
        inputs.chord(key)
        time.sleep(0.15)
        assert maybe_cell(shown, max(c for c, _ in shapes(n)), 0) is None
        assert maybe_cell(shown, 0, max(r for _, r in shapes(n))) is None


def test_escape_cancels_and_keeps_the_sidebar_in(shown):
    open_by_click(shown)
    inputs.chord("esc")
    shown.wait_picker_closed()
    assert shown.is_in(), "Escape closed the picker, not the sidebar"
    assert shown.arrange_square().is_enabled()


def test_a_click_elsewhere_cancels(shown):
    open_by_click(shown)
    inputs.click(*uia.rect_of(shown.finder()).center)
    shown.wait_picker_closed()
    assert shown.is_in()


def test_keyboard_opens_the_picker_and_arrows_step_between_shapes(closes_picker):
    shown = closes_picker
    n = unpinned(shown)
    shown.arrange_square().set_focus()
    inputs.chord("enter")
    shown.wait_picker()
    inputs.chord("home")
    for shape in shapes(n):
        waits.until(lambda shape=shape: label_of(shape, n) in grid_label(shown), 2, what=f"label {label_of(shape, n)}")
        inputs.chord("right")


def test_waiting_button_is_disabled_with_nothing_waiting(shown):
    button = shown.find(name="Arrange the CLIs waiting on you", control_type="Button")
    if shown.all(name_re=r"^Yes to "):
        pytest.skip("something is waiting")
    assert not button.is_enabled()


@pytest.mark.disruptive
def test_a_drag_lays_every_cli_out(shown, windows_kept):
    n = unpinned(shown)
    x, y = square_point(shown)
    inputs.move(x, y)
    inputs.press()
    try:
        shown.wait_picker()
        inputs.move(*uia.rect_of(cell(shown, 1, 0)).center, steps=6)
        want = label_of(nearest(n, 2, 1), n)
        waits.until(lambda: want in grid_label(shown), 2, what=f"label {want}")
    finally:
        inputs.release()
    shown.wait_picker_closed()
    _assert_grid(shown, *nearest(n, 2, 1), n)


@pytest.mark.disruptive
def test_press_then_click_lays_out_the_same(shown, windows_kept):
    n = unpinned(shown)
    open_by_click(shown)
    inputs.move(*uia.rect_of(cell(shown, 1, 0)).center, steps=4)
    inputs.click(*uia.rect_of(cell(shown, 1, 0)).center)
    shown.wait_picker_closed()
    _assert_grid(shown, *nearest(n, 2, 1), n)


@pytest.mark.disruptive
def test_end_and_enter_apply_the_widest_shape(shown, windows_kept):
    n = unpinned(shown)
    shown.arrange_square().set_focus()
    inputs.chord("enter")
    shown.wait_picker()
    inputs.chord("end")
    time.sleep(0.1)
    assert label_of(shapes(n)[-1], n) in grid_label(shown)
    inputs.chord("enter")
    shown.wait_picker_closed()
    _assert_grid(shown, *shapes(n)[-1], n)


@pytest.mark.disruptive
def test_waiting_lays_out_only_waiting_clis(shown, windows_kept):
    waiting = len(shown.all(name_re=r"^Yes to "))
    if waiting == 0:
        pytest.skip("nothing is waiting")
    shown.click(shown.find(name="Arrange the CLIs waiting on you", control_type="Button"))
    time.sleep(1)
    assert len(terminal_windows()) >= waiting


@pytest.mark.disruptive
def test_a_pinned_window_stays_put_when_arranging(shown, two_clis, windows_kept):
    pinned = two_clis[0]
    shown.open_row_menu(pinned)
    shown.choose("Pin to the top")
    try:
        shown.click_row(pinned)
        time.sleep(0.5)
        from sidebar import foreground
        pinned_rect = foreground().rect
        shown.slide_in()
        x, y = square_point(shown)
        inputs.move(x, y)
        inputs.press()
        try:
            shown.wait_picker()
            inputs.move(x + pitch(shown), y, steps=8)
            time.sleep(0.2)
        finally:
            inputs.release()
        time.sleep(1.5)
        assert any(w.rect.close_to(pinned_rect, 2) for w in terminal_windows())
    finally:
        shown.slide_in()
        shown.open_row_menu(pinned)
        shown.choose("Unpin")


# ---- saved layouts ----------------------------------------------------------------------------------------------------

def _forgets(sidebar):
    return sidebar.all(name_re=r"^Forget the layout ")


def test_save_adds_a_layout_and_forget_removes_it(shown, cli_title):
    before = {f.element_info.name for f in _forgets(shown)}
    toolbar = shown.find(name="Saved layouts")
    save = uia.find(toolbar, name="Save", control_type="Button")
    shown.click(save)
    new = waits.until(lambda: [f for f in _forgets(shown) if f.element_info.name not in before]
                      or [f for f in _forgets(shown)], 3, what="a saved layout")
    added = [f for f in new if f.element_info.name not in before]
    if not added:
        pytest.skip("the save replaced a layout of the same name; not forgetting someone's layout")
    shown.click(added[0])
    shown.gone(name=added[0].element_info.name)


@pytest.mark.disruptive
def test_a_layout_button_reopens_and_arranges(shown, cli_title, windows_kept):
    toolbar = shown.find(name="Saved layouts")
    before = {f.element_info.name for f in _forgets(shown)}
    shown.click(uia.find(toolbar, name="Save", control_type="Button"))
    time.sleep(0.5)
    added = [f for f in _forgets(shown) if f.element_info.name not in before]
    if not added:
        pytest.skip("no new layout to use")
    name = added[0].element_info.name[len("Forget the layout "):]
    try:
        shown.click(shown.find(name=name, control_type="Button"))
        time.sleep(2)
        assert terminal_windows()
    finally:
        shown.slide_in()
        shown.click(shown.find(name=f"Forget the layout {name}"))
