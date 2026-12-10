import { Badge, Button, Textbox } from "@mindattic/electron-react";
import { useState } from "react";
import type { ChatQuestion } from "../../../shared/chat-contract";
import type { TurnBlock } from "../model/transcript";
import { chatClient } from "../useTranscript";
import { AskFrame } from "./AskFrame";
import type { AskKey } from "./permission";
import {
  answerQuestions,
  emptyDraft,
  nextActive,
  questionKeyAction,
  questionsValid,
  resolvedAnswers,
  setOther,
  toggleOption,
  type QuestionDraft,
} from "./question";

export type QuestionBlock = Extract<TurnBlock, { type: "question" }>;

function QuestionView({
  question,
  draft,
  active,
  busy,
  onChange,
  onActivate,
}: {
  readonly question: ChatQuestion;
  readonly draft: QuestionDraft;
  readonly active: boolean;
  readonly busy: boolean;
  readonly onChange: (draft: QuestionDraft, picked: boolean) => void;
  readonly onActivate: () => void;
}) {
  return (
    <div
      className={active ? "orch-question orch-question--active" : "orch-question"}
      onFocus={onActivate}
      onPointerDown={onActivate}
      data-testid="chat-question-item"
    >
      <div className="orch-question__head">
        {question.header && <Badge kind="info">{question.header}</Badge>}
        <span>{question.question}</span>
        {question.multiSelect && <span className="orch-chat__meta">Pick any</span>}
      </div>
      <div className="orch-question__options" role={question.multiSelect ? "group" : "radiogroup"}>
        {question.options.map((o, i) => {
          const picked = draft.picked.includes(o.label);
          return (
            <button
              key={o.label}
              type="button"
              className={picked ? "orch-question__option orch-question__option--picked" : "orch-question__option"}
              role={question.multiSelect ? "checkbox" : "radio"}
              aria-checked={picked}
              disabled={busy}
              onClick={() => {
                onChange(toggleOption(question, draft, o.label), !picked);
              }}
            >
              <span className="orch-question__label">
                {i < 9 && <span className="orch-chat__meta">{i + 1} </span>}
                {o.label}
              </span>
              {o.description && <span className="orch-question__description">{o.description}</span>}
            </button>
          );
        })}
      </div>
      <Textbox
        value={draft.other}
        onValueChange={(v) => {
          onChange(setOther(question, draft, v), false);
        }}
        placeholder={question.multiSelect ? "Other (sent after the options picked)" : "Other (sent instead of an option)"}
        aria-label={`Other answer to ${question.question}`}
        disabled={busy}
      />
    </div>
  );
}

/**
 * An AskUserQuestion request (M.ORCH-T3672): a card per question with its header chip, its options (one or, for a
 * multi-select question, any) with their descriptions, an Other field, and one Submit for them all, enabled once every
 * question is answered as ChatHost requires. Keys 1 to 9 pick in the active question, Enter submits. A question.resolved
 * from any page shows the answers Claude got and takes the controls away.
 */
export function QuestionCard({ chatId, block }: { readonly chatId: string; readonly block: QuestionBlock }) {
  const { questions } = block;
  const [drafts, setDrafts] = useState<readonly QuestionDraft[]>(() => questions.map(() => emptyDraft));
  const [active, setActive] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const waiting = block.answers === undefined;
  const valid = questionsValid(questions, drafts);
  const update = (index: number, draft: QuestionDraft, picked: boolean) => {
    setDrafts((ds) => ds.map((d, i) => (i === index ? draft : d)));
    setActive(picked ? nextActive(questions, index) : index);
    setError(null);
  };
  const submit = () => {
    setBusy(true);
    setError(null);
    const client = chatClient(chatId);
    answerQuestions((params) => client.respondQuestion(params), chatId, block.id, questions, drafts)
      .catch((e: unknown) => {
        setError(e instanceof Error ? e.message : String(e));
      })
      .finally(() => {
        setBusy(false);
      });
  };
  const onKey = (key: AskKey, armed: boolean) => {
    const action = questionKeyAction(key, { resolved: !waiting, busy, armed, active, questions, drafts });
    if (action === null) return false;
    if (action.type === "submit") submit();
    else {
      const q = questions[action.question];
      const draft = drafts[action.question] ?? emptyDraft;
      if (q) update(action.question, toggleOption(q, draft, action.label), !draft.picked.includes(action.label));
    }
    return true;
  };
  const resolved = block.answers === undefined ? null : block.answers === null ? "Cancelled" : "Answered";
  const shown = block.answers === undefined ? null : resolvedAnswers(questions, block.answers);
  const title = (
    <>
      <span className="orch-ask__icon" aria-hidden>
        ?
      </span>
      {questions.length === 1 ? "Claude has a question" : `Claude has ${String(questions.length)} questions`}
    </>
  );
  return (
    <AskFrame title={title} resolved={resolved} onKey={onKey} testId="chat-question">
      {waiting ? (
        <>
          {questions.map((q, i) => (
            <QuestionView
              key={q.question}
              question={q}
              draft={drafts[i] ?? emptyDraft}
              active={questions.length > 1 && i === active}
              busy={busy}
              onChange={(d, picked) => {
                update(i, d, picked);
              }}
              onActivate={() => {
                setActive(i);
              }}
            />
          ))}
          <div className="orch-ask__actions">
            <Button variant="primary" label="Submit" busy={busy} disabled={busy || !valid} onClick={submit} />
          </div>
          {error && <div className="orch-chat__notice orch-chat__notice--error">{error}</div>}
        </>
      ) : (
        shown && (
          <dl className="orch-question__answers">
            {shown.map((a) => (
              <div key={a.question}>
                <dt>
                  {a.header && <Badge kind="info">{a.header}</Badge>} {a.question}
                </dt>
                <dd>{a.answer}</dd>
              </div>
            ))}
          </dl>
        )
      )}
    </AskFrame>
  );
}
