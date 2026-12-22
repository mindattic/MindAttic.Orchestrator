"""WCAG 2.2 AA in the slide-in sidebar (M.ORCH-T5156, docs/research/WCAG_2_2_AA_SIDEBAR.md): Tab reaches every control and
each shows focus (a ring on buttons and rows, the border turning the focus colour on text fields, with no ring or glow
outside them), targets are 24 CSS px or keep 24 px clear, every control has a name, a button stands as tall as a text box,
and Shift+F10 or the Menu key opens a row's menu."""
import time

import pytest
from autowinnav import dpi, inputs, screen, uia, waits, windows

from sidebar import ARRANGE_SQUARE

TAB_LIMIT = 80
TARGET_PX = 24
# A changed pixel differs from its unfocused self by more than this in some channel.
CHANGED = 40
FIELD_TYPES = {"Edit", "ComboBox"}


def _px(sidebar, css):
    """css px on SideBar's monitor, in physical pixels (UIA rects and screenshots are physical)."""
    return dpi.to_physical(css, dpi.dpi_of_window(sidebar.hwnd))


def _inside(sidebar, rect):
    r = sidebar.rect
    return rect.width > 0 and rect.height > 0 and r.left <= rect.left and rect.right <= r.right and \
        r.top <= rect.top and rect.bottom <= r.bottom


def _band(image, inner, outer):
    """The pixels of image (cropped to outer) inside outer but outside inner, as (x, y) in image coordinates."""
    out = []
    for y in range(outer.height):
        for x in range(outer.width):
            ax, ay = outer.left + x, outer.top + y
            if not inner.contains(ax, ay):
                out.append((x, y))
    return out


def _changed(before, after, points):
    return sum(1 for p in points
               if max(abs(int(a) - int(b)) for a, b in zip(before.getpixel(p)[:3], after.getpixel(p)[:3])) > CHANGED)


def _grow(rect, by):
    return type(rect)(rect.left - by, rect.top - by, rect.right + by, rect.bottom + by)


def _focus_stops(sidebar):
    """Tab from Find through the sidebar until focus comes back round: each stop's element, rect and a screenshot of it
    (grown 6 css px) while focused, then the same rect once focus has moved on."""
    sidebar.click(sidebar.finder())
    first = uia.focused()
    stops, seen = [], set()
    for _ in range(TAB_LIMIT):
        el = uia.focused()
        if el is None:
            break
        rect = uia.rect_of(el)
        key = (el.element_info.control_type, el.element_info.name, rect.left, rect.top)
        if key in seen:
            break
        seen.add(key)
        area = _grow(rect, _px(sidebar, 6))
        focused_shot = screen.grab(area)
        inputs.chord("tab")
        time.sleep(0.15)
        stops.append((el, rect, area, focused_shot, screen.grab(area)))
        now = uia.focused()
        if now is not None and first is not None and now.element_info.name == first.element_info.name and \
                now.element_info.control_type == first.element_info.control_type:
            break
    return stops


@pytest.fixture
def stops(shown):
    found = [s for s in _focus_stops(shown) if _inside(shown, s[1])]
    if len(found) < 3:
        pytest.skip("Tab reached fewer than three controls in the sidebar")
    inputs.chord("esc")
    return found


def test_tab_reaches_find_the_arrange_square_and_the_tree(stops):
    types = {s[0].element_info.control_type for s in stops}
    names = [s[0].element_info.name for s in stops]
    assert "Edit" in types, names
    assert ARRANGE_SQUARE in names, names
    assert types & {"Tree", "TreeItem"}, names


def test_every_focus_stop_shows_focus(stops):
    hidden = []
    for el, rect, area, focused_shot, unfocused_shot in stops:
        points = [(x, y) for y in range(area.height) for x in range(area.width)]
        if _changed(focused_shot, unfocused_shot, points) < 2 * max(rect.width, rect.height) // 3:
            hidden.append(el.element_info.name or el.element_info.control_type)
    assert not hidden, f"no visible focus on: {hidden}"


def test_text_fields_show_focus_by_border_colour_not_a_ring(stops):
    fields = [s for s in stops if s[0].element_info.control_type in FIELD_TYPES]
    if not fields:
        pytest.skip("no text field among the focus stops")
    for el, rect, area, focused_shot, unfocused_shot in fields:
        local = type(rect)(rect.left - area.left, rect.top - area.top, rect.right - area.left, rect.bottom - area.top)
        edge = max(1, rect.height // 15)  # the 1px border and its 1px inset shadow, at any scale
        border = [(x, y) for y in range(local.top, local.bottom) for x in range(local.left, local.right)
                  if x < local.left + edge or x >= local.right - edge or y < local.top + edge or y >= local.bottom - edge]
        outside = _band(focused_shot, rect, area)
        name = el.element_info.name
        assert _changed(focused_shot, unfocused_shot, border) >= len(border) // 2, f"{name}: border didn't change colour"
        assert _changed(focused_shot, unfocused_shot, outside) <= len(outside) // 50, f"{name}: a ring or glow outside it"


def test_every_focus_stop_is_a_24px_target(shown, stops):
    small = []
    for el, rect, *_ in stops:
        if el.element_info.control_type == "DataGrid":
            continue  # the arrange picker: its cells are checked below
        if min(rect.width, rect.height) < _px(shown, TARGET_PX) - 1:
            small.append((el.element_info.name, rect.width, rect.height))
    assert not small, small


def test_every_visible_button_is_a_24px_target(shown):
    small = []
    for b in shown.all(control_type="Button"):
        rect = uia.rect_of(b)
        if not _inside(shown, rect):
            continue
        if min(rect.width, rect.height) < _px(shown, TARGET_PX) - 1:
            small.append((b.element_info.name, rect.width, rect.height))
    assert not small, small


def test_arrange_cells_keep_a_24px_pitch(shown):
    """The picker opens on its own window (M.ORCH-T5216): its cells keep the 24px pitch and a name each."""
    inputs.click(*uia.rect_of(shown.arrange_square()).center)
    try:
        root = shown.picker_root()
        a, b, c = (waits.for_element(root, timeout=3.0, automation_id=f"orch-arrange-cell-{col}-{row}")
                   for col, row in ((0, 0), (1, 0), (0, 1)))
        ra, rb, rc = uia.rect_of(a), uia.rect_of(b), uia.rect_of(c)
        assert rb.center[0] - ra.center[0] >= _px(shown, TARGET_PX) - 1, (ra, rb)
        assert rc.center[1] - ra.center[1] >= _px(shown, TARGET_PX) - 1, (ra, rc)
        assert min(ra.width, ra.height) >= _px(shown, 20) - 1, ra
        assert a.element_info.name == "Column 1, row 1", a.element_info.name
        grid = waits.for_element(root, timeout=3.0, control_type="DataGrid")
        assert grid.element_info.name.startswith("Arrange CLI windows: "), grid.element_info.name
    finally:
        inputs.chord("esc")
        shown.wait_picker_closed()


def test_every_control_has_a_name(shown):
    nameless = []
    for kind in ("Button", "Edit", "ComboBox", "CheckBox", "Slider", "DataGrid", "Tree"):
        for el in shown.all(control_type=kind):
            if _inside(shown, uia.rect_of(el)) and not el.element_info.name.strip():
                nameless.append((kind, uia.rect_of(el)))
    assert not nameless, nameless


def test_a_button_is_as_tall_as_the_find_box(shown):
    find = uia.rect_of(shown.finder())
    cog = uia.rect_of(shown.all(name="Settings", control_type="Button")[0])
    assert abs(cog.height - find.height) <= _px(shown, 1), (cog, find)
    saves = [b for b in shown.all(name_re=r"^Save", control_type="Button") if _inside(shown, uia.rect_of(b))]
    for save in saves:
        assert abs(uia.rect_of(save).height - find.height) <= _px(shown, 1), (save.element_info.name, find)


@pytest.mark.parametrize("keys", ["shift+f10", "apps"])
def test_menu_key_opens_the_highlighted_rows_menu(shown, cli_title, keys):
    shown.click(shown.finder())
    inputs.chord("tab")
    tree = waits.until(lambda: (f := uia.focused()) is not None and f.element_info.control_type in {"Tree", "TreeItem"}
                       and f, 2, 0.05, "focus in the tree")
    assert tree
    # Shift+F10 or the Menu key with the desktop in front opens Explorer's desktop menu, which then held the foreground
    # from every later test (M.ORCH-T5232): send it only to SideBar's sidebar.
    fg = windows.foreground()
    assert fg is not None and fg.hwnd == shown.hwnd, f"the sidebar isn't in front ({fg}); not sending {keys} to it"
    inputs.chord(keys)
    try:
        shown.wait_menu()
    finally:
        shown.close_menus()
