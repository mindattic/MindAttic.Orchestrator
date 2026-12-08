// The tray model (M.ORCH-T3751). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  closeHides,
  dotBitmap,
  RESTART_DAEMON_TIP,
  TRAY_DOT,
  TRAY_IDS,
  TRAY_TOOLTIP,
  trayAction,
  trayMenu,
  trayModel,
} from "../src/shared/tray.ts";

void test("the tray menu is WPF's: Show, New CLI, Restart Daemon, then Exit", () => {
  const items = trayMenu();
  assert.deepEqual(
    items.map((item) => item.label ?? item.type),
    ["Show", "New CLI…", "Restart Daemon", "separator", "Exit"],
  );
  const restart = items.find((item) => item.id === TRAY_IDS.restartDaemon);
  assert.ok(restart);
  assert.equal(restart.enabled, false);
  assert.equal(restart.toolTip, RESTART_DAEMON_TIP);
  assert.ok(
    items
      .filter((item) => item.id !== TRAY_IDS.restartDaemon && item.type !== "separator")
      .every((item) => item.enabled !== false),
  );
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
  assert.equal(trayAction(TRAY_IDS.restartDaemon), undefined);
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
