// The prompt queue panel reorders, removes and sends next through cmd.prompts.* (M.ORCH-T3734). Run only when the owner
// asks: npm run test:e2e, after npx mindattic-electron build.
import type { Page } from "@playwright/test";
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const item = (id: string, text: string, isSending = false) => ({
  id,
  text,
  order: id,
  by: "someone",
  at: "2026-12-08T00:00:00Z",
  state: isSending ? "sending" : "queued",
  isSending,
  node: null,
  images: id === "b" ? [{ sha256: "abc123", ext: ".png", bytes: 34_816 }] : [],
});

const prompts = {
  queues: [
    {
      sessionId: "s1",
      items: [item("a", "first", true), item("b", "second"), item("c", "third")],
      countText: "3 queued",
    },
  ],
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: {
    state: { prompts },
    methods: {
      "cmd.prompts.reorder": () => true,
      "cmd.prompts.remove": () => true,
      "cmd.prompts.deliverNow": () => true,
    },
  },
});

test.beforeEach(async ({ window }) => {
  await window.evaluate(() => (location.hash = "#/code/panel/prompts"));
  await expect(window.getByText("3 queued")).toBeVisible();
});

const row = (window: Page, text: string) => window.getByTestId("prompt-queue-item").filter({ hasText: text });

test("Move up reorders through cmd.prompts.reorder", async ({ window, fakeHost }) => {
  await row(window, "third").getByRole("button", { name: "Move up" }).click();
  const call = await fakeHost.calls.waitFor("cmd.prompts.reorder");
  expect(call.params).toEqual({ sessionId: "s1", itemId: "c", index: 1 });
});

test("Remove and Send next call their commands", async ({ window, fakeHost }) => {
  await row(window, "second").getByRole("button", { name: "Remove" }).click();
  expect((await fakeHost.calls.waitFor("cmd.prompts.remove")).params).toEqual({ sessionId: "s1", itemId: "b" });
  await row(window, "third").getByRole("button", { name: "Send next" }).click();
  expect((await fakeHost.calls.waitFor("cmd.prompts.deliverNow")).params).toEqual({ sessionId: "s1", itemId: "c" });
});

test("a sending item can't change, an image shows its tile and the header hides the list", async ({ window }) => {
  await expect(row(window, "first").getByRole("button", { name: "Remove" })).toBeDisabled();
  await expect(row(window, "second").getByText("PNG · 34 KB")).toBeVisible();
  await window.getByRole("button", { name: /3 queued/ }).click();
  await expect(window.getByTestId("prompt-queue-item")).toHaveCount(0);
});

test.describe("with the image's bytes", () => {
  const pixel =
    "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
  test.use({
    fakeHostOptions: {
      state: { prompts },
      methods: { "cmd.prompts.image": () => pixel },
    },
  });

  test("a queued image draws as its thumbnail (M.ORCH-T4029)", async ({ window, fakeHost }) => {
    expect((await fakeHost.calls.waitFor("cmd.prompts.image")).params).toEqual({
      sessionId: "s1",
      sha256: "abc123",
      ext: ".png",
    });
    await expect(row(window, "second").getByRole("img", { name: "PNG · 34 KB" })).toHaveAttribute("src", pixel);
  });
});

test.describe("composing", () => {
  const tabs = {
    logins: [
      {
        login: "someone@example.com",
        tabs: [
          { id: "s1", kind: "terminal", repo: "MindAttic.Orchestrator", title: "Orchestrator" },
          { id: "c1", kind: "chat", repo: null, title: "A chat" },
        ],
      },
    ],
  };
  test.use({
    fakeHostOptions: {
      state: { prompts, tabs },
      methods: { "cmd.prompts.queue": () => ({ queued: ["s1"], problems: [] }) },
    },
  });

  test("Send queues the draft on the chosen terminal CLI (M.ORCH-T4050)", async ({ window, fakeHost }) => {
    const compose = window.getByTestId("prompt-compose");
    await compose.getByRole("checkbox", { name: "MindAttic.Orchestrator · someone@example.com" }).check();
    await compose.getByRole("checkbox", { name: "A chat · someone@example.com (chat)" }).check();
    await compose.getByRole("textbox", { name: "Prompt" }).fill("carry on");
    await compose.getByRole("button", { name: "Send" }).click();
    expect((await fakeHost.calls.waitFor("cmd.prompts.queue")).params).toEqual({ sessionIds: ["s1"], text: "carry on", images: [] });
    await expect(compose.getByRole("status")).toContainText("Queued on 1 CLI.");
    await expect(compose.getByRole("textbox", { name: "Prompt" })).toHaveValue("");
  });
});
