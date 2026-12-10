// Question cards (M.ORCH-T3672): single, multi and Other answers produce the chat.question.respond payload ChatHost
// takes, Submit waits until every question is answered, and keys pick or submit only on a waiting card. Run only when
// the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import type { ChatQuestion, ChatQuestionRespondParams } from "../src/shared/chat-contract.ts";
import type { AskKey } from "../src/renderer/chat/asks/permission.ts";
import {
  answerQuestions,
  emptyDraft,
  nextActive,
  questionKeyAction,
  questionResponse,
  questionsValid,
  resolvedAnswers,
  setOther,
  toggleOption,
  type QuestionDraft,
  type QuestionKeyState,
} from "../src/renderer/chat/asks/question.ts";

const single: ChatQuestion = {
  question: "Which database?",
  header: "Database",
  multiSelect: false,
  options: [
    { label: "SQLite", description: "A file" },
    { label: "Postgres", description: "A server" },
  ],
};

const multi: ChatQuestion = {
  question: "Which platforms?",
  header: "Platforms",
  multiSelect: true,
  options: [
    { label: "Windows", description: "" },
    { label: "Linux", description: "" },
    { label: "macOS", description: "" },
  ],
};

function key(name: string, extra: Partial<AskKey> = {}): AskKey {
  return { key: name, ctrlKey: false, altKey: false, metaKey: false, fromTextField: false, ...extra };
}

function keyState(drafts: readonly QuestionDraft[], extra: Partial<QuestionKeyState> = {}): QuestionKeyState {
  return { resolved: false, busy: false, armed: true, active: 0, questions: [single, multi], drafts, ...extra };
}

void test("a single-select pick sends its label", () => {
  const draft = toggleOption(single, emptyDraft, "Postgres");
  assert.deepEqual(questionResponse("c1", "r1", [single], [draft]), {
    chatId: "c1",
    requestId: "r1",
    answers: { "Which database?": "Postgres" },
  });
});

void test("a single-select question keeps one option and drops it when picked again", () => {
  const first = toggleOption(single, emptyDraft, "SQLite");
  const second = toggleOption(single, first, "Postgres");
  assert.deepEqual(second.picked, ["Postgres"]);
  assert.deepEqual(toggleOption(single, second, "Postgres").picked, []);
  assert.equal(toggleOption(single, emptyDraft, "Oracle"), emptyDraft);
});

void test("multi-select picks send every label in order", () => {
  let draft = toggleOption(multi, emptyDraft, "Linux");
  draft = toggleOption(multi, draft, "Windows");
  draft = toggleOption(multi, draft, "macOS");
  draft = toggleOption(multi, draft, "Windows");
  assert.deepEqual(questionResponse("c1", "r1", [multi], [draft]), {
    chatId: "c1",
    requestId: "r1",
    answers: { "Which platforms?": ["Linux", "macOS"] },
  });
});

void test("Other replaces a single-select option and is sent alone", () => {
  const picked = toggleOption(single, emptyDraft, "SQLite");
  const draft = setOther(single, picked, "  DuckDB ");
  assert.deepEqual(draft.picked, []);
  assert.deepEqual(questionResponse("c1", "r1", [single], [draft]), {
    chatId: "c1",
    requestId: "r1",
    answers: {},
    other: { "Which database?": "DuckDB" },
  });
  assert.deepEqual(toggleOption(single, draft, "SQLite"), { picked: ["SQLite"], other: "" });
});

void test("Other follows a multi-select question's labels", () => {
  const draft = setOther(multi, toggleOption(multi, emptyDraft, "Linux"), "FreeBSD");
  assert.deepEqual(questionResponse("c1", "r1", [multi], [draft]), {
    chatId: "c1",
    requestId: "r1",
    answers: { "Which platforms?": ["Linux"] },
    other: { "Which platforms?": "FreeBSD" },
  });
});

void test("Submit waits until every question has an answer", () => {
  assert.equal(questionsValid([single, multi], [emptyDraft, emptyDraft]), false);
  const one = toggleOption(single, emptyDraft, "SQLite");
  assert.equal(questionsValid([single, multi], [one, emptyDraft]), false);
  assert.equal(questionsValid([single, multi], [one, setOther(multi, emptyDraft, "   ")]), false);
  assert.equal(questionsValid([single, multi], [one, setOther(multi, emptyDraft, "BeOS")]), true);
  assert.equal(questionsValid([single], [{ picked: ["SQLite", "Postgres"], other: "" }]), false);
  assert.equal(questionsValid([single], [{ picked: ["Oracle"], other: "" }]), false);
});

void test("answerQuestions sends the payload through respondQuestion", async () => {
  const sent: ChatQuestionRespondParams[] = [];
  await answerQuestions(
    (p) => {
      sent.push(p);
      return Promise.resolve({});
    },
    "c1",
    "r1",
    [single, multi],
    [toggleOption(single, emptyDraft, "SQLite"), toggleOption(multi, emptyDraft, "Linux")],
  );
  assert.deepEqual(sent, [
    { chatId: "c1", requestId: "r1", answers: { "Which database?": "SQLite", "Which platforms?": ["Linux"] } },
  ]);
});

void test("number keys pick in the active question, never from a text field", () => {
  const drafts = [emptyDraft, emptyDraft];
  assert.deepEqual(questionKeyAction(key("2"), keyState(drafts)), { type: "pick", question: 0, label: "Postgres" });
  assert.deepEqual(questionKeyAction(key("3"), keyState(drafts, { active: 1 })), { type: "pick", question: 1, label: "macOS" });
  assert.equal(questionKeyAction(key("3"), keyState(drafts)), null);
  assert.equal(questionKeyAction(key("1", { fromTextField: true }), keyState(drafts)), null);
  assert.equal(questionKeyAction(key("1", { ctrlKey: true }), keyState(drafts)), null);
  assert.equal(questionKeyAction(key("1"), keyState(drafts, { armed: false })), null);
  assert.equal(questionKeyAction(key("1"), keyState(drafts, { resolved: true })), null);
  assert.equal(questionKeyAction(key("1"), keyState(drafts, { busy: true })), null);
});

void test("Enter submits only once every question is answered", () => {
  assert.equal(questionKeyAction(key("Enter"), keyState([emptyDraft, emptyDraft])), null);
  const done = [toggleOption(single, emptyDraft, "SQLite"), toggleOption(multi, emptyDraft, "Linux")];
  assert.deepEqual(questionKeyAction(key("Enter"), keyState(done)), { type: "submit" });
  assert.deepEqual(questionKeyAction(key("Enter", { fromTextField: true }), keyState(done)), { type: "submit" });
});

void test("a single-select pick moves the keys on to the next question", () => {
  assert.equal(nextActive([single, multi], 0), 1);
  assert.equal(nextActive([single, multi], 1), 1);
  assert.equal(nextActive([single], 0), 0);
});

void test("a resolved card shows each question's answer, or nothing when cancelled", () => {
  assert.deepEqual(resolvedAnswers([single, multi], { "Which database?": "SQLite", "Which platforms?": "Linux, FreeBSD" }), [
    { header: "Database", question: "Which database?", answer: "SQLite" },
    { header: "Platforms", question: "Which platforms?", answer: "Linux, FreeBSD" },
  ]);
  assert.equal(resolvedAnswers([single], null), null);
});
