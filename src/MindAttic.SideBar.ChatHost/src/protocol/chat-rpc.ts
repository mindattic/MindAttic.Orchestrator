import { z } from "zod";

/** ChatHost's session methods (docs/electron/protocol.md section 7). */

export const permissionModes = ["default", "acceptEdits", "bypassPermissions", "plan", "dontAsk", "auto"] as const;
export type ChatPermissionMode = (typeof permissionModes)[number];

/** idle: no turn running; running: a turn is running or queued; waiting: a tool or question is waiting for the person's answer. */
export type ChatState = "idle" | "running" | "waiting";

export const chatCreateParams = z.object({
  /** The login email; "" is the global login. */
  login: z.string(),
  cwd: z.string().min(1),
  model: z.string().min(1).optional(),
  permissionMode: z.enum(permissionModes).optional(),
  title: z.string().min(1).optional(),
  /** The CLI the chat runs (M.ORCH-T4883): Claude when absent, else another engine ChatHost has: Codex, Gemini (Antigravity),
   * Kimi, or Lite, the in-process API-key loop (M.ORCH-T5342). */
  provider: z.enum(["Claude", "Codex", "Gemini", "Kimi", "Lite"]).optional(),
  /** Runs the chat's claude.exe elevated (M.ORCH-T4886): Windows asks for consent when its first message starts it. Claude only. */
  elevated: z.boolean().optional(),
  /** A Claude session id (M.ORCH-T4855): the chat's first query resumes that session instead of starting a fresh one. */
  resume: z.uuid().optional(),
  /** The claim's agent id a dispatched ticket's chat runs as (M.ORCH-T4861): its claude.exe gets it as MINDATTIC_AGENT_ID. */
  agentId: z
    .string()
    .regex(/^[A-Za-z0-9_-]{1,64}$/)
    .optional(),
});
export type ChatCreateParams = z.infer<typeof chatCreateParams>;
export interface ChatCreated {
  readonly chatId: string;
}

export const chatAttachment = z.discriminatedUnion("kind", [
  /** PNG, JPEG, GIF or WebP, sent as an image block. */
  z.object({ kind: z.literal("image"), mediaType: z.string(), dataBase64: z.string() }),
  /** A file or folder, absolute or relative to the chat's cwd, sent as an @path mention (relative inside the cwd, full outside it). */
  z.object({ kind: z.literal("file"), path: z.string().min(1) }),
]);
export type ChatAttachment = z.infer<typeof chatAttachment>;

export const chatSendParams = z
  .object({
    chatId: z.string().min(1),
    text: z.string(),
    attachments: z.array(chatAttachment).optional(),
  })
  .refine((p) => p.text.trim() !== "" || (p.attachments?.length ?? 0) > 0, { path: ["text"], error: "A message needs text or an attachment" });
export type ChatSendParams = z.infer<typeof chatSendParams>;
export interface ChatSent {
  readonly messageId: string;
}

export const chatSubscribeParams = z.object({
  chatId: z.string().min(1),
  /** The first seq wanted of the events the chat already has; without it only what follows is sent. */
  fromSeq: z.number().int().min(1).optional(),
});
export type ChatSubscribeParams = z.infer<typeof chatSubscribeParams>;

export const chatUnsubscribeParams = z.object({
  chatId: z.string().min(1),
});
export type ChatUnsubscribeParams = z.infer<typeof chatUnsubscribeParams>;

export const chatHistoryParams = z.object({
  chatId: z.string().min(1),
  /** Only events whose seq is below this; without it the newest. */
  beforeSeq: z.number().int().min(1).optional(),
  limit: z.number().int().min(1).max(500),
});
export type ChatHistoryParams = z.infer<typeof chatHistoryParams>;

export const chatSearchFilesParams = z.object({
  chatId: z.string().min(1),
  query: z.string(),
  limit: z.number().int().min(1).max(200).optional(),
});
export type ChatSearchFilesParams = z.infer<typeof chatSearchFilesParams>;

/** `chat.interrupt`, `chat.models` and `chat.commands` name only the chat. */
export const chatIdParams = z.object({
  chatId: z.string().min(1),
});
export type ChatIdParams = z.infer<typeof chatIdParams>;

/** `chat.shell` (M.ORCH-T5515): a `!` line's command, run in the chat's folder. */
export const chatShellParams = z.object({
  chatId: z.string().min(1),
  command: z.string().min(1).max(20_000),
});
export type ChatShellParams = z.infer<typeof chatShellParams>;

/** `chat.rewind` (M.ORCH-T5519): go back to just before the prompt `userMessageId`, whose text the page had as `text`. */
export const chatRewindParams = z.object({
  chatId: z.string().min(1),
  userMessageId: z.string().min(1),
  text: z.string().nullable().optional(),
});
export type ChatRewindParams = z.infer<typeof chatRewindParams>;

export const chatSetModeParams = z.object({
  chatId: z.string().min(1),
  mode: z.enum(permissionModes),
});
export type ChatSetModeParams = z.infer<typeof chatSetModeParams>;

export const chatSetModelParams = z.object({
  chatId: z.string().min(1),
  model: z.string().min(1),
});
export type ChatSetModelParams = z.infer<typeof chatSetModelParams>;

export const chatDequeueParams = z.object({
  chatId: z.string().min(1),
  messageId: z.string().min(1),
});
export type ChatDequeueParams = z.infer<typeof chatDequeueParams>;

/** `chat.permission.respond` (and its alias `chat.respond`): the person's answer to a `permission.request`. */
export const chatPermissionRespondParams = z.object({
  chatId: z.string().min(1),
  requestId: z.string().min(1),
  decision: z.enum(["allow", "allowAlways", "deny"]),
  /** Told to Claude with a deny. */
  message: z.string().optional(),
  /** The tool's input as the person changed it, for an allow. */
  updatedInput: z.record(z.string(), z.unknown()).optional(),
});
export type ChatPermissionRespondParams = z.infer<typeof chatPermissionRespondParams>;

/** `chat.question.respond`: the person's answer to a `question.request`, by question text. */
export const chatQuestionRespondParams = z.object({
  chatId: z.string().min(1),
  requestId: z.string().min(1),
  /** Each question's chosen option label, or labels for a multi-select one. */
  answers: z.record(z.string(), z.union([z.string(), z.array(z.string())])),
  /** The free text typed for a question instead of, or for a multi-select one besides, its options. */
  other: z.record(z.string(), z.string()).optional(),
});
export type ChatQuestionRespondParams = z.infer<typeof chatQuestionRespondParams>;

export const chatCloseParams = z.object({
  chatId: z.string().min(1),
});
export type ChatCloseParams = z.infer<typeof chatCloseParams>;

/** `chat.reopen`: brings a closed chat back; its next message resumes its Claude session. */
export const chatReopenParams = z.object({
  chatId: z.string().min(1),
});
export type ChatReopenParams = z.infer<typeof chatReopenParams>;

export const chatRenameParams = z.object({
  chatId: z.string().min(1),
  title: z.string().trim().min(1).max(200),
});
export type ChatRenameParams = z.infer<typeof chatRenameParams>;

export interface ChatInfo {
  readonly chatId: string;
  readonly login: string;
  readonly cwd: string;
  readonly title: string;
  readonly state: ChatState;
  /** The Claude session's id once its first query said it; a restarted query resumes it. */
  readonly sdkSessionId: string | null;
  readonly model: string | null;
  readonly permissionMode: ChatPermissionMode | null;
  /** The engine it runs (chat.create's provider); null for Claude. */
  readonly provider: string | null;
  /** Set only by a ChatHost started in fake mode (M.ORCH-T4772): the chat streams scripted text and spends nothing. */
  readonly fake?: true;
}

/** UiHost's `chat.launchEnv` result (section 5). `env` holds a credential: never log it. */
export interface ChatLaunch {
  readonly claudeExe: string;
  readonly cwd: string;
  readonly env: Readonly<Record<string, string | null>>;
  readonly billing: string;
  readonly settingSources: readonly string[];
}

/** UiHost's `flow.report` params: ChatHost's gauges and totals at `atUtc`. */
export interface FlowReport {
  readonly chatsOpen: number;
  readonly turnsRunning: number;
  readonly heldMessages: number;
  readonly waitingAsks: number;
  readonly eventsTotal: number;
  readonly messagesTotal: number;
  /** ISO 8601 UTC time of the counts. */
  readonly atUtc: string;
}

/** UiHost's `flow.report` result: when to report again. */
export interface FlowReported {
  readonly intervalMs: number;
  /** ParkIdleCliMinutes (M.ORCH-T4871): chats idle this long have their claude.exe ended; zero or less: never. */
  readonly parkIdleMinutes?: number;
  /** ArchiveIdleChatHours (M.ORCH-T5106): chats idle this long since their transcript's last event are archived; zero or less: never. */
  readonly archiveIdleChatHours?: number;
}

/** `chathost.drain` (M.ORCH-T3714): how long to wait for no turn running and no message held. */
export const chatHostDrainParams = z.object({
  timeoutMs: z.number().int().min(0).max(86_400_000),
});
export type ChatHostDrainParams = z.infer<typeof chatHostDrainParams>;
/** drained: ChatHost stops right after answering; otherwise it keeps running and says what was still busy. */
export type ChatHostDrained = { readonly drained: true } | { readonly drained: false; readonly turnsRunning: number; readonly heldMessages: number };
