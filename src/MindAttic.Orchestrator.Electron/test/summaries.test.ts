// A tool card's one-line summary and its result's preview (M.ORCH-T3668). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { mcpName, RESULT_PREVIEW_LINES, resultPreview, toolSummary } from "../src/renderer/chat/tools/summaries.ts";

void test("Read names the file and the lines it read", () => {
  assert.equal(toolSummary("Read", { file_path: "src/x.cs" }), "Read src/x.cs");
  assert.equal(toolSummary("Read", { file_path: "src/x.cs", offset: 10, limit: 71 }), "Read src/x.cs (lines 10-80)");
  assert.equal(toolSummary("Read", { file_path: "src/x.cs", limit: 20 }), "Read src/x.cs (lines 1-20)");
  assert.equal(toolSummary("Read", { file_path: "src/x.cs", offset: 300 }), "Read src/x.cs (from line 300)");
});

void test("Grep and Glob quote the pattern and name where they looked", () => {
  assert.equal(toolSummary("Grep", { pattern: "pattern", path: "src" }), 'Grep "pattern" in src');
  assert.equal(toolSummary("Grep", { pattern: "x", glob: "*.ts" }), 'Grep "x" (*.ts)');
  assert.equal(toolSummary("Glob", { pattern: "**/*.cs" }), 'Glob "**/*.cs"');
  assert.equal(toolSummary("Glob", { pattern: "*.md", path: "docs" }), 'Glob "*.md" in docs');
});

void test("Bash shows the command's first line", () => {
  assert.equal(toolSummary("Bash", { command: "npm run build" }), "Bash: npm run build");
  assert.equal(toolSummary("Bash", { command: "cd src\nnpm test" }), "Bash: cd src ...");
});

void test("WebFetch and WebSearch name the url and the query", () => {
  assert.equal(toolSummary("WebFetch", { url: "https://example.com", prompt: "p" }), "Fetch https://example.com");
  assert.equal(toolSummary("WebSearch", { query: "react virtual" }), 'Search "react virtual"');
});

void test("Task and Agent name the subagent's job and type", () => {
  assert.equal(toolSummary("Task", { description: "Find callers", subagent_type: "Explore", prompt: "..." }), "Agent: Find callers (Explore)");
  assert.equal(toolSummary("Agent", { description: "Review", prompt: "..." }), "Agent: Review");
});

void test("TodoWrite counts what is done", () => {
  const todos = [
    { content: "a", status: "completed", activeForm: "A" },
    { content: "b", status: "in_progress", activeForm: "B" },
    { content: "c", status: "pending", activeForm: "C" },
  ];
  assert.equal(toolSummary("TodoWrite", { todos }), "Update todos (1 of 3 done)");
});

void test("MCP tools read as server: tool, and unknown tools by name", () => {
  assert.deepEqual(mcpName("mcp__claude-artifacts__get_artifact"), { server: "claude-artifacts", tool: "get_artifact" });
  assert.equal(toolSummary("mcp__claude-artifacts__get_artifact", { slug: "x" }), "claude-artifacts: get_artifact");
  assert.equal(mcpName("Read"), null);
  assert.equal(toolSummary("SomethingNew", {}), "SomethingNew");
});

void test("missing fields leave the summary readable", () => {
  assert.equal(toolSummary("Read", undefined), "Read ");
  assert.equal(toolSummary("Bash", null), "Bash: ");
});

void test("a result over 200 lines opens on its first 40", () => {
  const short = Array.from({ length: 200 }, (_, i) => String(i)).join("\n");
  assert.deepEqual(resultPreview(short), { text: short, hiddenLines: 0 });
  const long = Array.from({ length: 201 }, (_, i) => String(i)).join("\n");
  const preview = resultPreview(long);
  assert.equal(preview.text.split("\n").length, RESULT_PREVIEW_LINES);
  assert.equal(preview.hiddenLines, 201 - RESULT_PREVIEW_LINES);
});
