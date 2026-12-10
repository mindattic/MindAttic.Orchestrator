import type { ChatOk, ChatQuestion, ChatQuestionRespondParams } from "../../../shared/chat-contract";
import type { AskKey } from "./permission";

/** What the person has given one question so far: the option labels picked and the Other text typed. */
export interface QuestionDraft {
  readonly picked: readonly string[];
  readonly other: string;
}

export const emptyDraft: QuestionDraft = { picked: [], other: "" };

/**
 * Picks or unpicks an option. A multi-select question toggles the label; a single-select one takes it as its only
 * answer (clearing Other, whose text would replace it) or, picked again, drops it.
 */
export function toggleOption(question: ChatQuestion, draft: QuestionDraft, label: string): QuestionDraft {
  if (!question.options.some((o) => o.label === label)) return draft;
  const has = draft.picked.includes(label);
  if (question.multiSelect)
    return { ...draft, picked: has ? draft.picked.filter((l) => l !== label) : [...draft.picked, label] };
  return has ? { ...draft, picked: [] } : { picked: [label], other: "" };
}

/** Types the Other text; on a single-select question it replaces the picked option, as ChatHost reads it. */
export function setOther(question: ChatQuestion, draft: QuestionDraft, other: string): QuestionDraft {
  return question.multiSelect || other.trim() === "" ? { ...draft, other } : { picked: [], other };
}

/** Whether ChatHost would take this answer (M.ORCH-T3656): something given, known labels, one at most when single-select. */
export function questionAnswered(question: ChatQuestion, draft: QuestionDraft): boolean {
  const picked = draft.picked.filter((l) => l !== "");
  if (picked.some((l) => !question.options.some((o) => o.label === l))) return false;
  if (!question.multiSelect && picked.length > 1) return false;
  return picked.length > 0 || draft.other.trim() !== "";
}

/** Every question answered: Submit is enabled only then. */
export function questionsValid(questions: readonly ChatQuestion[], drafts: readonly QuestionDraft[]): boolean {
  return questions.every((q, i) => questionAnswered(q, drafts[i] ?? emptyDraft));
}

/**
 * The chat.question.respond answer, by question text: a single-select question's label, or a multi-select one's
 * labels, and the trimmed Other text where any was typed.
 */
export function questionResponse(
  chatId: string,
  requestId: string,
  questions: readonly ChatQuestion[],
  drafts: readonly QuestionDraft[],
): ChatQuestionRespondParams {
  const answers: Record<string, string | readonly string[]> = {};
  const other: Record<string, string> = {};
  questions.forEach((q, i) => {
    const draft = drafts[i] ?? emptyDraft;
    const text = draft.other.trim();
    const picked = draft.picked.filter((l) => l !== "");
    if (q.multiSelect) {
      if (picked.length > 0) answers[q.question] = picked;
    } else if (text === "" && picked.length > 0) answers[q.question] = picked[0] ?? "";
    if (text !== "") other[q.question] = text;
  });
  return Object.keys(other).length > 0 ? { chatId, requestId, answers, other } : { chatId, requestId, answers };
}

/** Sends a question card's answer through `respond` (the ChatClient's respondQuestion). */
export function answerQuestions(
  respond: (params: ChatQuestionRespondParams) => Promise<ChatOk>,
  chatId: string,
  requestId: string,
  questions: readonly ChatQuestion[],
  drafts: readonly QuestionDraft[],
): Promise<ChatOk> {
  return respond(questionResponse(chatId, requestId, questions, drafts));
}

export interface QuestionKeyState {
  readonly resolved: boolean;
  readonly busy: boolean;
  /** False for ASK_KEY_GUARD_MS after the card took focus by itself. */
  readonly armed: boolean;
  /** The question number keys pick in. */
  readonly active: number;
  readonly questions: readonly ChatQuestion[];
  readonly drafts: readonly QuestionDraft[];
}

export type QuestionKeyAction =
  | { readonly type: "pick"; readonly question: number; readonly label: string }
  | { readonly type: "submit" };

/**
 * What a key pressed on the focused card does: 1 to 9 pick the active question's option of that number (never from a
 * text field, where a digit is typing), Enter submits once every question is answered. Null when it does nothing.
 */
export function questionKeyAction(key: AskKey, state: QuestionKeyState): QuestionKeyAction | null {
  if (state.resolved || state.busy || !state.armed || key.ctrlKey || key.altKey || key.metaKey) return null;
  if (key.key === "Enter") return questionsValid(state.questions, state.drafts) ? { type: "submit" } : null;
  if (key.fromTextField || !/^[1-9]$/.test(key.key)) return null;
  const option = state.questions[state.active]?.options[Number(key.key) - 1];
  return option === undefined ? null : { type: "pick", question: state.active, label: option.label };
}

/** The question number keys move on to after a pick: the next one once a single-select question is answered. */
export function nextActive(questions: readonly ChatQuestion[], active: number): number {
  const q = questions[active];
  return q !== undefined && !q.multiSelect && active + 1 < questions.length ? active + 1 : active;
}

/** What a resolved card says: each question's answer as Claude got it, or that the request was cancelled. */
export function resolvedAnswers(
  questions: readonly ChatQuestion[],
  answers: Readonly<Record<string, string>> | null,
): { readonly header: string; readonly question: string; readonly answer: string }[] | null {
  if (answers === null) return null;
  return questions.map((q) => ({ header: q.header, question: q.question, answer: answers[q.question] ?? "" }));
}
