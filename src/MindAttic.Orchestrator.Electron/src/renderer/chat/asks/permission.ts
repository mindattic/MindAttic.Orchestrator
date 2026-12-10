import type { ChatOk, ChatPermissionDecision, ChatPermissionRespondParams } from "../../../shared/chat-contract";

/** The answers a permission card gives, in the order of its buttons and keys 1, 2 and 3. */
export const permissionKeys: Readonly<Record<string, ChatPermissionDecision>> = { "1": "allow", "2": "allowAlways", "3": "deny" };

/** The key fields a permission card reads, as a KeyboardEvent carries them. */
export interface AskKey {
  readonly key: string;
  readonly ctrlKey: boolean;
  readonly altKey: boolean;
  readonly metaKey: boolean;
  /** The key came from a text field (the deny message box or the composer), where a digit is typing. */
  readonly fromTextField: boolean;
}

export interface PermissionKeyState {
  /** The request was answered, from this page or any other. */
  readonly resolved: boolean;
  /** An answer from this card is on its way. */
  readonly busy: boolean;
  readonly allowAlways: boolean;
  /** False for ASK_KEY_GUARD_MS after the card took focus by itself, so keys typed on into it answer nothing. */
  readonly armed: boolean;
}

/** How long a card that took focus by itself ignores its keys. */
export const ASK_KEY_GUARD_MS = 400;

/** What a key pressed on the focused card answers, or null when it answers nothing. */
export function permissionKeyDecision(key: AskKey, state: PermissionKeyState): ChatPermissionDecision | null {
  if (state.resolved || state.busy || !state.armed || key.fromTextField || key.ctrlKey || key.altKey || key.metaKey) return null;
  const decision = permissionKeys[key.key];
  if (decision === undefined) return null;
  return decision === "allowAlways" && !state.allowAlways ? null : decision;
}

/** The answer to a permission request; a deny carries the person's message when they wrote one. */
export function permissionResponse(
  chatId: string,
  requestId: string,
  decision: ChatPermissionDecision,
  message = "",
): ChatPermissionRespondParams {
  const note = message.trim();
  if (decision === "deny" && note !== "") return { chatId, requestId, decision, message: note };
  return { chatId, requestId, decision };
}

/** Sends a permission card's answer through `respond` (the ChatClient's respondPermission). */
export function answerPermission(
  respond: (params: ChatPermissionRespondParams) => Promise<ChatOk>,
  chatId: string,
  requestId: string,
  decision: ChatPermissionDecision,
  message?: string,
): Promise<ChatOk> {
  return respond(permissionResponse(chatId, requestId, decision, message));
}

const destinations: Readonly<Record<string, string>> = {
  session: "for this session",
  localSettings: "in this project's local settings",
  projectSettings: "in the project's settings",
  userSettings: "in your user settings",
};

function record(value: unknown): Readonly<Record<string, unknown>> | null {
  return typeof value === "object" && value !== null ? (value as Record<string, unknown>) : null;
}

function strings(value: unknown): string[] {
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === "string" && v !== "") : [];
}

/** One PermissionUpdate as Claude Code writes its rules: Bash(npm test:*), Edit, acceptEdits mode, access to a folder. */
function updateName(update: Readonly<Record<string, unknown>>): string {
  switch (update.type) {
    case "addRules":
    case "replaceRules": {
      const rules = Array.isArray(update.rules) ? update.rules : [];
      return rules
        .map(record)
        .filter((r) => r !== null && typeof r.toolName === "string")
        .map((r) => {
          const content = typeof r?.ruleContent === "string" && r.ruleContent !== "" ? `(${r.ruleContent})` : "";
          return `${String(r?.toolName)}${content}`;
        })
        .join(", ");
    }
    case "setMode":
      return typeof update.mode === "string" ? `${update.mode} mode` : "";
    case "addDirectories": {
      const dirs = strings(update.directories);
      return dirs.length > 0 ? `access to ${dirs.join(", ")}` : "";
    }
    default:
      return "";
  }
}

/**
 * The rule Allow always keeps, named from ChatHost's suggestions (the SDK's PermissionUpdates), with where it is kept:
 * "Bash(npm test:*) for this session". Empty when the suggestions name nothing readable.
 */
export function permissionRuleName(suggestions: readonly unknown[]): string {
  const parts = suggestions
    .map(record)
    .filter((u) => u !== null)
    .map((u) => {
      const name = updateName(u);
      const where = typeof u.destination === "string" ? destinations[u.destination] : undefined;
      return name !== "" && where !== undefined ? `${name} ${where}` : name;
    })
    .filter((p) => p !== "");
  return parts.join("; ");
}

/** The Allow always button's label, naming the rule when the suggestions name one. */
export function allowAlwaysLabel(suggestions: readonly unknown[]): string {
  const rule = permissionRuleName(suggestions);
  return rule === "" ? "Allow always" : `Allow always: ${rule}`;
}

/** What a resolved card says it was answered with. */
export function decisionText(decision: ChatPermissionDecision): string {
  switch (decision) {
    case "allow":
      return "Allowed";
    case "allowAlways":
      return "Always allowed";
    case "deny":
      return "Denied";
  }
}

/** The element focused when an ask appears, as the card reads it. */
export interface FocusedElement {
  /** An input, textarea or contenteditable. */
  readonly editable: boolean;
  /** Its text, when editable. */
  readonly text: string;
}

/**
 * Whether a waiting ask takes focus when it appears: always, except from a text field the person is typing in (the
 * composer with a draft), so their next keys never answer the ask.
 */
export function askTakesFocus(focused: FocusedElement | null): boolean {
  return focused === null || !focused.editable || focused.text === "";
}
