import { z } from "zod";

/** ChatHost's session methods (docs/electron/protocol.md section 7). */

export const permissionModes = ["default", "acceptEdits", "bypassPermissions", "plan", "dontAsk", "auto"] as const;
export type ChatPermissionMode = (typeof permissionModes)[number];

/** idle: no turn running; running: a turn is running or queued; waiting: a tool is waiting for its permission answer. */
export type ChatState = "idle" | "running" | "waiting";

export const chatCreateParams = z.object({
  /** The login email; "" is the global login. */
  login: z.string(),
  cwd: z.string().min(1),
  model: z.string().min(1).optional(),
  permissionMode: z.enum(permissionModes).optional(),
  title: z.string().min(1).optional(),
});
export type ChatCreateParams = z.infer<typeof chatCreateParams>;
export interface ChatCreated {
  readonly chatId: string;
}

export const chatSendParams = z.object({
  chatId: z.string().min(1),
  text: z.string().min(1),
  attachments: z.array(z.unknown()).optional(),
});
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

export const chatCloseParams = z.object({
  chatId: z.string().min(1),
});
export type ChatCloseParams = z.infer<typeof chatCloseParams>;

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
}

/** UiHost's `chat.launchEnv` result (section 5). `env` holds a credential: never log it. */
export interface ChatLaunch {
  readonly claudeExe: string;
  readonly cwd: string;
  readonly env: Readonly<Record<string, string | null>>;
  readonly billing: string;
  readonly settingSources: readonly string[];
}
