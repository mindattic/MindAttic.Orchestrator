import type { Options, SDKMessage, SDKUserMessage } from "@anthropic-ai/claude-agent-sdk";
import { describe, expect, it } from "vitest";
import type { Logger } from "../src/log.js";
import type { ChatLaunch } from "../src/protocol/chat-rpc.js";
import { ChatSession, chatIdVariable, sessionKindVariable, type ChatQuery, type QueryFn } from "../src/sessions/ChatSession.js";

const log: Logger = { log: () => undefined, info: () => undefined, warn: () => undefined, error: () => undefined };

const launch: ChatLaunch = {
  claudeExe: "claude.exe",
  cwd: "C:/repo",
  env: { CLAUDE_CONFIG_DIR: "C:/logins/someone", MINDATTIC_CLAUDE_BILLING: "token", ANTHROPIC_API_KEY: null },
  billing: "token",
  settingSources: ["user", "project", "local"],
};

/** A query that never answers, so the options it was started with can be read. */
function idleQuery(prompt: AsyncIterable<SDKUserMessage>, sent: SDKUserMessage[]): ChatQuery {
  void (async () => {
    for await (const message of prompt) sent.push(message);
  })();
  return {
    [Symbol.asyncIterator]: (): AsyncIterator<SDKMessage> => ({ next: () => new Promise<never>(() => undefined) }),
    close: () => undefined,
    interrupt: () => Promise.resolve(),
    setPermissionMode: () => Promise.resolve(undefined),
    setModel: () => Promise.resolve(),
    supportedModels: () => Promise.resolve([]),
    supportedCommands: () => Promise.resolve([]),
  } as unknown as ChatQuery;
}

describe("A chat's claude.exe environment", () => {
  it("carries the launch's variables, its chat id and session kind chat, and reads user, project and local settings", async () => {
    const started: Options[] = [];
    const sent: SDKUserMessage[] = [];
    const queryFn: QueryFn = ({ prompt, options }) => {
      started.push(options);
      return idleQuery(prompt, sent);
    };
    const session = new ChatSession({
      chatId: "chat-7",
      login: "someone@example.com",
      cwd: "C:/repo",
      title: "repo",
      queryFn,
      launchEnv: () => Promise.resolve(launch),
      onEvent: () => undefined,
      log,
    });

    await session.send({ content: "Hi", text: "Hi", attachmentCount: 0 });

    expect(started).toHaveLength(1);
    const env = started[0]?.env ?? {};
    expect(env[chatIdVariable]).toBe("chat-7");
    expect(env[sessionKindVariable]).toBe("chat");
    expect(env.CLAUDE_CONFIG_DIR).toBe("C:/logins/someone");
    expect(env.MINDATTIC_CLAUDE_BILLING).toBe("token");
    expect("ANTHROPIC_API_KEY" in env).toBe(false);
    expect(started[0]?.settingSources).toEqual(["user", "project", "local"]);
    session.close();
  });
});
