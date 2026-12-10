import type { CanUseTool } from "@anthropic-ai/claude-agent-sdk";
import { describe, expect, it } from "vitest";
import type { ChatEventBody } from "../src/protocol/chat-events.js";
import { Questions } from "../src/sessions/Questions.js";

type AskOptions = Parameters<CanUseTool>[2];

const input = {
  questions: [
    {
      question: "Which library?",
      header: "Library",
      multiSelect: false,
      options: [
        { label: "date-fns", description: "Small" },
        { label: "luxon", description: "Zones" },
      ],
    },
    {
      question: "Which features?",
      header: "Features",
      multiSelect: true,
      options: [
        { label: "Auth", description: "Sign-in" },
        { label: "Cache", description: "Faster" },
        { label: "Logs", description: "Tracing" },
      ],
    },
  ],
};

function setup(): { questions: Questions; events: ChatEventBody[]; options: AskOptions; controller: AbortController } {
  const events: ChatEventBody[] = [];
  const controller = new AbortController();
  const options = { signal: controller.signal, toolUseID: "tool-1" } as AskOptions;
  return { questions: new Questions((body) => events.push(body)), events, options, controller };
}

function requestId(events: ChatEventBody[]): string {
  const request = events.find((e) => e.kind === "question.request");
  if (request?.kind !== "question.request") throw new Error("No question.request");
  return request.requestId;
}

describe("Questions", () => {
  it("raises question.request with each question's header, options and multi-select flag", () => {
    const { questions, events, options } = setup();
    void questions.ask(input, options);
    expect(events[0]).toMatchObject({
      kind: "question.request",
      toolUseId: "tool-1",
      questions: [
        { question: "Which library?", header: "Library", multiSelect: false, options: [{ label: "date-fns", description: "Small" }, { label: "luxon", description: "Zones" }] },
        { question: "Which features?", header: "Features", multiSelect: true },
      ],
    });
  });

  it("answers a single-select and a multi-select question with the chosen options", async () => {
    const { questions, events, options } = setup();
    const result = questions.ask(input, options);
    const id = requestId(events);
    expect(questions.respond(id, { answers: { "Which library?": "luxon", "Which features?": ["Auth", "Logs"] } })).toBe(true);
    const answers = { "Which library?": "luxon", "Which features?": "Auth, Logs" };
    await expect(result).resolves.toEqual({ behavior: "allow", updatedInput: { ...input, answers } });
    expect(events.at(-1)).toEqual({ kind: "question.resolved", requestId: id, answers });
  });

  it("takes Other free text instead of a single-select option and after multi-select ones", async () => {
    const { questions, events, options } = setup();
    const result = questions.ask(input, options);
    questions.respond(requestId(events), {
      answers: { "Which features?": ["Cache"] },
      other: { "Which library?": " dayjs ", "Which features?": "Metrics" },
    });
    await expect(result).resolves.toMatchObject({
      behavior: "allow",
      updatedInput: { answers: { "Which library?": "dayjs", "Which features?": "Cache, Metrics" } },
    });
  });

  it("refuses an answer that leaves a question out, picks two for a single-select one or names no option", () => {
    const { questions, events, options } = setup();
    void questions.ask(input, options);
    const id = requestId(events);
    expect(() => questions.respond(id, { answers: { "Which library?": "luxon" } })).toThrow(/has no answer/);
    expect(() => questions.respond(id, { answers: { "Which library?": ["luxon", "date-fns"], "Which features?": "Auth" } })).toThrow(/takes one option/);
    expect(() => questions.respond(id, { answers: { "Which library?": "moment", "Which features?": "Auth" } })).toThrow(/not an option/);
    expect(() => questions.respond(id, { answers: { "Which colour?": "red" } })).toThrow(/not one of/);
    expect(questions.pending).toHaveLength(1);
  });

  it("keeps a waiting request for a page that subscribes again until it is answered", () => {
    const { questions, events, options } = setup();
    void questions.ask(input, options);
    const id = requestId(events);
    const { kind: _kind, ...raised } = events[0] as Extract<ChatEventBody, { kind: "question.request" }>;
    expect(questions.pending).toEqual([raised]);
    questions.respond(id, { answers: { "Which library?": "luxon", "Which features?": "Auth" } });
    expect(questions.pending).toEqual([]);
    expect(questions.respond(id, { answers: {} })).toBe(false);
  });

  it("denies a request the query cancels or the chat ends", async () => {
    const { questions, events, options, controller } = setup();
    const cancelled = questions.ask(input, options);
    controller.abort();
    await expect(cancelled).resolves.toMatchObject({ behavior: "deny" });
    const ended = questions.ask(input, { ...options, signal: new AbortController().signal });
    questions.denyAll("The chat was closed.");
    await expect(ended).resolves.toEqual({ behavior: "deny", message: "The chat was closed." });
    expect(events.filter((e) => e.kind === "question.resolved")).toEqual([
      expect.objectContaining({ answers: null }),
      expect.objectContaining({ answers: null }),
    ]);
  });
});
