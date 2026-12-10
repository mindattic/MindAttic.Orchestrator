// Edit, MultiEdit, Write and NotebookEdit cards (M.ORCH-T3669): edits become unified diffs with 3 lines of context and
// new files show whole. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import { diffHunks, fileChange, languageOf, lineDiff, unifiedDiff } from "../src/renderer/chat/tools/diff.ts";

void test("a single edit is a hunk of its removed then added lines between kept ones", () => {
  assert.equal(unifiedDiff("a\nb\nc\n", "a\nB\nc\n"), "@@ -1,3 +1,3 @@\n a\n-b\n+B\n c");
  const change = fileChange("Edit", { file_path: "D:\\x\\y.ts", old_string: "let x = 1;", new_string: "const x = 1;\nuse(x);" });
  assert.deepEqual(change, {
    kind: "diff",
    path: "D:\\x\\y.ts",
    diff: "@@ -1,1 +1,2 @@\n-let x = 1;\n+const x = 1;\n+use(x);",
    added: 2,
    removed: 1,
    replaceAll: false,
  });
});

void test("changes far apart are separate hunks with three lines of context; close ones join", () => {
  const old = Array.from({ length: 20 }, (_, i) => `l${String(i + 1)}`);
  const changed = old.map((line) => (line === "l2" || line === "l18" ? `${line}!` : line));
  const hunks = diffHunks(lineDiff(old, changed));
  assert.equal(hunks.length, 2);
  assert.deepEqual(
    hunks.map((h) => [h.oldStart, h.oldLines, h.newStart, h.newLines]),
    [
      [1, 5, 1, 5],
      [15, 6, 15, 6],
    ],
  );
  const near = old.map((line) => (line === "l5" || line === "l11" ? `${line}!` : line));
  assert.equal(diffHunks(lineDiff(old, near)).length, 1);
});

void test("a multi edit diffs each edit and adds their counts", () => {
  const change = fileChange("MultiEdit", {
    file_path: "src/a.cs",
    edits: [
      { old_string: "one", new_string: "uno" },
      { old_string: "two\nthree", new_string: "two", replace_all: true },
    ],
  });
  assert.ok(change?.kind === "diff");
  assert.equal(change.diff, "@@ -1,1 +1,1 @@\n-one\n+uno\n@@ -1,2 +1,1 @@\n two\n-three");
  assert.equal(change.added, 1);
  assert.equal(change.removed, 2);
  assert.equal(change.replaceAll, true);
});

void test("replace_all is carried to the card", () => {
  const change = fileChange("Edit", { file_path: "a.txt", old_string: "x", new_string: "y", replace_all: true });
  assert.ok(change?.kind === "diff");
  assert.equal(change.replaceAll, true);
  assert.equal(change.diff, "@@ -1,1 +1,1 @@\n-x\n+y");
});

void test("a new file shows whole in its extension's language; a notebook cell as its source", () => {
  assert.deepEqual(fileChange("Write", { file_path: "C:\\p\\Thing.PS1", content: "<script>alert(1)</script>" }), {
    kind: "file",
    path: "C:\\p\\Thing.PS1",
    text: "<script>alert(1)</script>",
    lang: "ps1",
    note: "",
  });
  assert.deepEqual(fileChange("NotebookEdit", { notebook_path: "n.ipynb", cell_id: "c1", new_source: "# Hi", cell_type: "markdown", edit_mode: "insert" }), {
    kind: "file",
    path: "n.ipynb",
    text: "# Hi",
    lang: "markdown",
    note: "Insert cell c1",
  });
  assert.equal(languageOf("D:\\a.b\\Makefile"), "");
  assert.equal(languageOf("/x/.gitignore"), "");
  assert.equal(fileChange("Write", {}), null);
  assert.equal(fileChange("Read", { file_path: "a" }), null);
});

void test("identical text has no diff; added and removed blocks keep their order", () => {
  assert.equal(unifiedDiff("same\n", "same"), "");
  assert.equal(unifiedDiff("", "a\nb"), "@@ -0,0 +1,2 @@\n+a\n+b");
  assert.deepEqual(
    lineDiff(["a", "x", "b"], ["a", "y", "z", "b"]).map((l) => l.kind + l.text),
    [" a", "-x", "+y", "+z", " b"],
  );
});
