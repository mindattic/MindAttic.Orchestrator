import type { Options } from "@anthropic-ai/claude-agent-sdk";
import type { QueryFn } from "../sessions/ChatSession.js";

/**
 * CliLite on any member's login (M.ORCH-T5490, M.ORCH-T5493). A `Lite` chat runs one of two engines, picked by how its login
 * bills:
 *
 * - A Team or Ultra login (any launch that isn't billing `api`) runs Claude Code itself through the Agent SDK on that login's
 *   own subscription, the only way a plan may be used, with the session made lean: no SDK plugins, and no MCP servers only
 *   when `MINDATTIC_CLILITE_MCP` is off (M.ORCH-T5507). The login's hooks stay (the chat's setting sources are left as they are). Measured
 *   2026-12-19: ChatHost holds about 35 MB for every open session together; a session's claude.exe runs only while it works
 *   (about 415 MB) and is gone between turns, so an idle CliLite costs next to nothing.
 * - The Vault API key's launch (billing `api`) keeps the in-process Messages loop (`lite.ts`), billed per token to that key.
 */

/** The billing UiHost's launch names for the Vault's API key (Core's BillingModes.Api), in MINDATTIC_CLAUDE_BILLING. */
const billingVariable = "MINDATTIC_CLAUDE_BILLING";
const apiBilling = "api";

/** Whether `options` is the API key's launch, which bills the Vault key per token. */
export function billsApiKey(options: Options): boolean {
  return options.env?.[billingVariable] === apiBilling;
}

/**
 * Whether a CliLite keeps its login's MCP servers (M.ORCH-T5507): `MINDATTIC_CLILITE_MCP`, on unless it is `0`, `off` or
 * `false`. Since M.ORCH-T5503 a CliLite's claude.exe, and the MCP servers it starts, run only while a turn does, so they cost
 * memory only then.
 */
export const cliLiteMcpEnvVar = "MINDATTIC_CLILITE_MCP";
export function cliLiteKeepsMcp(env: NodeJS.ProcessEnv = process.env): boolean {
  const value = (env[cliLiteMcpEnvVar] ?? "").trim().toLowerCase();
  return !["0", "off", "false", "no"].includes(value);
}

/**
 * `options` made lean for a CliLite session on a member's login: no SDK plugins, and no MCP servers unless `keepMcp`
 * (the login's own MCP config is then read as Claude Code reads it); everything else kept.
 */
export function leanOptions(options: Options, keepMcp = false): Options {
  return keepMcp ? { ...options, plugins: [] } : { ...options, mcpServers: {}, strictMcpConfig: true, plugins: [] };
}

/** The `Lite` provider's engine: the API key's launch runs `apiEngine`, any member's login runs `sdkQuery` made lean. */
export function cliLiteQuery(apiEngine: QueryFn, sdkQuery: QueryFn): QueryFn {
  return (params) => (billsApiKey(params.options) ? apiEngine(params) : sdkQuery({ prompt: params.prompt, options: leanOptions(params.options, cliLiteKeepsMcp()) }));
}
