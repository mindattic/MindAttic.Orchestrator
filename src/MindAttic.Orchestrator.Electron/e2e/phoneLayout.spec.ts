// The phone layout below the breakpoint and the Compact layout command (M.ORCH-T3728). Run only when the owner asks:
// npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

test.use({ appPath: ".", appName: "MindAttic.Orchestrator" });

test("a phone-narrow window swaps the status bar for the touch bar and back", async ({ window }) => {
  await window.setViewportSize({ width: 1200, height: 800 });
  await expect(window.getByTestId("touch-bar")).toHaveCount(0);
  await window.setViewportSize({ width: 600, height: 900 });
  await expect(window.getByTestId("touch-bar")).toBeVisible();
  await expect(window.getByRole("button", { name: "Show people and tickets" })).toBeVisible();
  await expect(window.locator("html")).toHaveAttribute("data-orch-phone", "");
  await window.setViewportSize({ width: 1200, height: 800 });
  await expect(window.getByTestId("touch-bar")).toHaveCount(0);
});

test("the menu button opens the sidebar as a drawer", async ({ window }) => {
  await window.setViewportSize({ width: 600, height: 900 });
  await window.getByRole("button", { name: "Show people and tickets" }).click();
  await expect(window.locator("html")).toHaveAttribute("data-orch-drawer", "");
});

test("Compact layout turns the phone layout on at desktop width", async ({ window }) => {
  await window.setViewportSize({ width: 1200, height: 800 });
  await window.keyboard.press("Control+Shift+P");
  await window.getByRole("combobox").fill("Compact layout");
  await window.keyboard.press("Enter");
  await expect(window.getByTestId("touch-bar")).toBeVisible();
});

test("under the breakpoint the area tabs are a touch-sized bar at the bottom (M.ORCH-T3902)", async ({ window }) => {
  await window.setViewportSize({ width: 600, height: 900 });
  const bar = window.getByTestId("area-bar");
  await expect(bar).toBeVisible();
  const box = await bar.boundingBox();
  expect(box && box.y + box.height).toBeGreaterThan(850);
  for (const name of ["Code", "Tickets", "Flow"]) {
    const tab = bar.getByRole("tab", { name });
    const size = await tab.boundingBox();
    expect(size?.height ?? 0).toBeGreaterThanOrEqual(44);
    expect(size?.width ?? 0).toBeGreaterThanOrEqual(44);
  }
  await bar.getByRole("tab", { name: "Tickets" }).click();
  await expect(window.getByRole("search", { name: "Ticket filters" })).toBeVisible();
  await expect(window.getByRole("button", { name: "Send to the CLI" })).toHaveCount(0);
  await bar.getByRole("tab", { name: "Code" }).click();
  await expect(window.getByRole("button", { name: "Send to the CLI" })).toBeVisible();
});
