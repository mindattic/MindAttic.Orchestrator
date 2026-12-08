// The tray model (M.ORCH-T3751) and the daemon's state on it (M.ORCH-T4288). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  closeHides,
  daemonStateOf,
  dotBitmap,
  TRAY_DAEMON_LINE,
  TRAY_DOT,
  TRAY_DOT_DOWN,
  TRAY_DOT_UNKNOWN,
  TRAY_IDS,
  TRAY_TOOLTIP,
  trayAction,
  trayDot,
  trayIconName,
  trayMenu,
  trayModel,
  trayToolTip,
} from "../src/shared/tray.ts";

void test("the tray menu is WPF's: Show, New CLI, Restart Daemon, then Exit", () => {
  const items = trayMenu();
  assert.deepEqual(
    items.map((item) => item.label ?? item.type),
    ["Show", "New CLI…", "Restart Daemon", "separator", "Exit"],
  );
  const restart = items.find((item) => item.id === TRAY_IDS.restartDaemon);
  assert.ok(restart);
  assert.ok(
    items.filter((item) => item.type !== "separator" && item !== restart).every((item) => item.enabled !== false),
  );
});

void test("the menu opens with a disabled Daemon line once the state is read, and has none before", () => {
  const labels = (state: boolean | null) => trayMenu(state).map((item) => item.label ?? item.type);
  assert.deepEqual(labels(true), ["Daemon: running", "separator", "Show", "New CLI…", "Restart Daemon", "separator", "Exit"]);
  assert.equal(labels(false)[0], "Daemon: down");
  assert.equal(labels(null)[0], "Show");
  const line = trayMenu(false)[0];
  assert.ok(line);
  assert.equal(line.id, TRAY_DAEMON_LINE);
  assert.equal(line.enabled, false);
  assert.equal(trayAction(TRAY_DAEMON_LINE), undefined);
});

void test("Restart Daemon is enabled only while the daemon is down", () => {
  const enabled = (state: boolean | null) =>
    trayMenu(state).find((item) => item.id === TRAY_IDS.restartDaemon)?.enabled;
  assert.equal(enabled(false), true);
  assert.equal(enabled(true), false);
  assert.equal(enabled(null), false);
});

void test("the tooltip says daemon running or down, and neither before it is read", () => {
  assert.equal(trayToolTip(true), "MindAttic Orchestrator - daemon running");
  assert.equal(trayToolTip(false), "MindAttic Orchestrator - daemon down");
  assert.equal(trayToolTip(null), TRAY_TOOLTIP);
  assert.equal(trayModel("C:/data/tray.png", false).toolTip, trayToolTip(false));
  assert.deepEqual(trayModel("C:/data/tray.png", false).menu, trayMenu(false));
});

void test("the dot is green running, red down and grey before it is read, each in its own file", () => {
  assert.equal(trayDot(true), TRAY_DOT);
  assert.equal(trayDot(false), TRAY_DOT_DOWN);
  assert.equal(trayDot(null), TRAY_DOT_UNKNOWN);
  assert.deepEqual(TRAY_DOT_DOWN, [0xd9, 0x3b, 0x3b]);
  assert.equal(new Set([trayIconName(true), trayIconName(false), trayIconName(null)]).size, 3);
});

void test("only true and false off the channel are a read state", () => {
  assert.equal(daemonStateOf(true), true);
  assert.equal(daemonStateOf(false), false);
  assert.equal(daemonStateOf(null), null);
  assert.equal(daemonStateOf(undefined), null);
  assert.equal(daemonStateOf("true"), null);
});

void test("the model carries the icon, the tooltip and the menu", () => {
  const model = trayModel("C:/data/tray.png");
  assert.equal(model.icon, "C:/data/tray.png");
  assert.equal(model.toolTip, TRAY_TOOLTIP);
  assert.deepEqual(model.menu, trayMenu());
});

void test("each item maps to its action; New CLI runs the renderer's own command", () => {
  assert.deepEqual(trayAction(TRAY_IDS.show), { kind: "show" });
  assert.deepEqual(trayAction(TRAY_IDS.newCli), { kind: "run", command: "orchestrator.newCli" });
  assert.deepEqual(trayAction(TRAY_IDS.exit), { kind: "exit" });
  assert.deepEqual(trayAction(TRAY_IDS.restartDaemon), { kind: "run", command: "orchestrator.daemon.restart" });
  assert.equal(trayAction("something.else"), undefined);
});

void test("closing hides to the tray unless the app is quitting", () => {
  assert.equal(closeHides(false), true);
  assert.equal(closeHides(true), false);
});

void test("the icon is a filled dot on a transparent square", () => {
  const size = 16;
  const pixels = dotBitmap(size, TRAY_DOT);
  assert.equal(pixels.length, size * size * 4);
  const at = (x: number, y: number) => (y * size + x) * 4;
  assert.equal(pixels[at(0, 0) + 3], 0);
  assert.equal(pixels[at(8, 8) + 3], 255);
  assert.deepEqual([...pixels.slice(at(8, 8), at(8, 8) + 3)], [TRAY_DOT[2], TRAY_DOT[1], TRAY_DOT[0]]);
});
