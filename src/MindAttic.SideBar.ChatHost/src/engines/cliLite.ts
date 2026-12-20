import type { Options } from "@anthropic-ai/claude-agent-sdk";
import type { QueryFn } from "../sessions/ChatSession.js";

/**
 * CliLite on any member's login (M.ORCH-T5490, M.ORCH-T5493). A `Lite` chat runs one of two engines, picked by how its login
 * bills:
 *
 * - A Team or Ultra login (any launch that isn't billing `api`) runs Claude Code itself through the Agent SDK on that login's
 *   own subscription, the only way a plan may be used, with the session made lean: no MCP servers (`strictMcpConfig` with
 *   none given) and no SDK plugins. The login's hooks stay (the chat's setting sources are left as they are). Measured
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

/** `options` made lean for a CliLite session on a member's login: no MCP servers and no SDK plugins; everything else kept. */
export function leanOptions(options: Options): Options {
  return { ...options, mcpServers: {}, strictMcpConfig: true, plugins: [] };
}

/** The `Lite` provider's engine: the API key's launch runs `apiEngine`, any member's login runs `sdkQuery` made lean. */
export function cliLiteQuery(apiEngine: QueryFn, sdkQuery: QueryFn): QueryFn {
  return (params) => (billsApiKey(params.options) ? apiEngine(params) : sdkQuery({ prompt: params.prompt, options: leanOptions(params.options) }));
}
