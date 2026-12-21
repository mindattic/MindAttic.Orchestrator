// A local slash command's output (M.ORCH-T5510): /context and the like answer without a model turn, in the result's text.
// The normalizer shows it as the turn's answer, and still shows a hook's block of an ordinary message as an error
// (M.ORCH-T4915). Run only when the owner asks: npm test.
import type { SDKMessage, SDKUserMessage } from "@anthropic-ai/claude-agent-sdk";
import { describe, expect, it } from "vitest";
import { Normalizer } from "../src/events/normalize.js";
import { isSlashCommand } from "../src/sessions/ChatSession.js";

const zeroTurnResult = (text: string) =>
  ({
    type: "result",
    subtype: "success",
    is_error: false,
    num_turns: 0,
    result: text,
    duration_ms: 5,
    duration_api_ms: 0,
    total_cost_usd: 0,
    usage: { input_tokens: 0, output_tokens: 0, cache_read_input_tokens: 0, cache_creation_input_tokens: 0 },
    modelUsage: {},
    permission_denials: [],
    session_id: "s",
    uuid: "r",
  }) as unknown as SDKMessage;

const user = (content: SDKUserMessage["message"]["content"]) =>
  ({ type: "user", message: { role: "user", content }, parent_tool_use_id: null, session_id: "s" }) as SDKUserMessage;

describe("a zero-turn result", () => {
  it("answering a slash command is the turn's text", () => {
    const normalizer = new Normalizer();
    normalizer.sent("m1", true);
    const kinds = normalizer.normalize(zeroTurnResult("## Context Usage")).map((e) => e.kind);
    expect(kinds).toContain("text.delta");
    expect(kinds).not.toContain("error");
  });

  it("answering an ordinary message is still an error (a hook blocked it)", () => {
    const normalizer = new Normalizer();
    normalizer.sent("m1");
    const kinds = normalizer.normalize(zeroTurnResult("Blocked by hook")).map((e) => e.kind);
    expect(kinds).toContain("error");
    expect(kinds).not.toContain("text.delta");
  });
});

describe("isSlashCommand", () => {
  it("is true for a message whose text starts with /", () => {
    expect(isSlashCommand(user("/context"))).toBe(true);
    expect(isSlashCommand(user([{ type: "text", text: "  /compact" }]))).toBe(true);
  });

  it("is false otherwise", () => {
    expect(isSlashCommand(user("what is /context?"))).toBe(false);
    expect(isSlashCommand(user([]))).toBe(false);
  });
});
