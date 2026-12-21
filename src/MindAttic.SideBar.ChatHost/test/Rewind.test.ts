// Double-Esc's rewind in ChatHost (M.ORCH-T5519): where a session is cut to go back to just before a prompt. Run only when
// the owner asks: npm test.
import { describe, expect, it } from "vitest";
import { promptText, rewindPoint } from "../src/sessions/Rewind.js";

const line = (o: unknown) => JSON.stringify(o);
const transcript = [
  line({ type: "user", uuid: "u1", parentUuid: null, promptId: "p1", message: { content: "first" } }),
  line({ type: "assistant", uuid: "a1", parentUuid: "u1", message: { content: [] } }),
  line({ type: "user", uuid: "r1", parentUuid: "a1", promptId: "p1", message: { content: [{ type: "tool_result", content: "x" }] } }),
  line({ type: "user", uuid: "side", parentUuid: "a1", isSidechain: true, message: { content: "second" } }),
  line({ type: "user", uuid: "u2", parentUuid: "a2", promptId: "p2", message: { content: [{ type: "text", text: "second" }] } }),
  "{ broken",
];

describe("rewindPoint", () => {
  it("keeps the parent of the prompt found by uuid", () => {
    expect(rewindPoint(transcript, "u2", null)).toEqual({ keepThrough: "a2" });
  });

  it("finds it by promptId, skipping the tool result that shares it", () => {
    expect(rewindPoint(transcript, "p1", null)).toEqual({ keepThrough: null });
  });

  it("falls back to the prompt's text, never a sidechain's", () => {
    expect(rewindPoint(transcript, "unknown", "second")).toEqual({ keepThrough: "a2" });
  });

  it("is undefined when the prompt isn't there", () => {
    expect(rewindPoint(transcript, "unknown", "never said")).toBeUndefined();
    expect(rewindPoint([], "u1", null)).toBeUndefined();
  });
});

describe("promptText", () => {
  it("reads string content and text blocks, and not tool results", () => {
    expect(promptText("hi")).toBe("hi");
    expect(promptText([{ type: "text", text: "a" }, { type: "image" }, { type: "text", text: "b" }])).toBe("a\nb");
    expect(promptText([{ type: "tool_result", content: "x" }])).toBeNull();
    expect(promptText(undefined)).toBeNull();
  });
});
