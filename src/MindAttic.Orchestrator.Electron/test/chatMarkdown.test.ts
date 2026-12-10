// Claude's answer as streaming markdown (M.ORCH-T3666): an unclosed fence is code while it streams, tables parse,
// links route to the app, the browser or nowhere, and the per-message Copy text. The kit's parser is imported from its
// files because its rich entry loads xterm, which needs a browser. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { parseMarkdown, type MdNode } from "../node_modules/@mindattic/electron-react/dist/rich/MarkdownView/parse.js";
import { MarkdownStream } from "../node_modules/@mindattic/electron-react/dist/rich/MarkdownView/streaming.js";
import { linkDestination, turnMarkdown } from "../src/renderer/chat/markdown/links.ts";
import type { TurnBlock } from "../src/renderer/chat/model/transcript.ts";

function streamed(chunks: readonly string[]): MdNode[][] {
  const stream = new MarkdownStream();
  for (const chunk of chunks) stream.append(chunk);
  return stream.blocks.map((block) => parseMarkdown(block.text, stream.env));
}

void test("an unclosed fence renders as code while it streams", () => {
  const blocks = streamed(["Here:\n\n```ts\n", "const x = 1;\n", "const y"]);
  assert.deepEqual(blocks.at(-1), [{ kind: "fence", lang: "ts", text: "const x = 1;\nconst y" }]);
});

void test("earlier blocks keep their identity as text streams in", () => {
  const stream = new MarkdownStream();
  stream.append("First paragraph.\n\nSecond");
  const first = stream.blocks[0];
  stream.append(" paragraph grows");
  assert.equal(stream.blocks[0], first);
  assert.equal(stream.blocks.at(-1)?.text, "Second paragraph grows");
});

void test("GitHub tables parse into a table", () => {
  const table = streamed(["| a | b |\n|---|--:|\n| 1 | 2 |\n"])[0]?.[0];
  assert.ok(table?.kind === "element");
  assert.equal(table.tag, "table");
});

void test("orchestrator:// links open in the app", () => {
  assert.deepEqual(linkDestination("orchestrator://ticket/m.orch-t3666"), {
    kind: "app",
    action: { kind: "ticket", id: "M.ORCH-T3666" },
  });
  assert.deepEqual(linkDestination("orchestrator://tickets"), {
    kind: "app",
    action: { kind: "route", route: { kind: "tickets" } },
  });
  assert.deepEqual(linkDestination("orchestrator://nowhere/x"), { kind: "inert" });
});

void test("http(s) links go to the browser", () => {
  assert.deepEqual(linkDestination("https://example.com/a?b=1"), { kind: "browser", url: "https://example.com/a?b=1" });
  assert.deepEqual(linkDestination("HTTP://example.com"), { kind: "browser", url: "http://example.com/" });
  assert.deepEqual(linkDestination("https://"), { kind: "inert" });
});

void test("every other scheme is inert", () => {
  for (const href of ["javascript:alert(1)", "file:///C:/x", "mailto:a@b.c", "vscode://x", "ms-settings:", "/relative", ""]) {
    assert.deepEqual(linkDestination(href), { kind: "inert" }, href);
  }
});

void test("Copy takes the turn's text blocks as markdown", () => {
  const blocks: TurnBlock[] = [
    { type: "text", id: "1", text: "Intro\n", done: true },
    { type: "thinking", id: "2", text: "hmm", done: true, startedAt: 0, endedAt: 1000 },
    { type: "text", id: "3", text: "  ", done: true },
    { type: "text", id: "4", text: "```ts\nx\n```", done: false },
  ];
  assert.equal(turnMarkdown(blocks), "Intro\n\n```ts\nx\n```");
  assert.equal(turnMarkdown([]), "");
});
