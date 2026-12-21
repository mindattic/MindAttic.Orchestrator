/**
 * M.ORCH-T5351: a CliLite chat in its own window. The renderer asks Main over this channel for the chats' windows; Main
 * opens or reuses one window per chat id on the solo-chat route and answers each window's handle.
 */
export const CHAT_WINDOW_OPEN_CHANNEL = "orchestrator:chat-window-open";

/** The hash route a chat's own window loads: the shell with the chat page alone. */
export const SOLO_CHAT_ROUTE = "/solo-chat";

/** The most chat ids one call opens. */
export const CHAT_WINDOWS_MAX = 64;

/** One chat's window: its handle in decimal (as windowHandleText gives it), or null when Windows gave none. */
export interface ChatWindowHandle {
  readonly chatId: string;
  readonly handle: string | null;
}

/** The marker in a chat window's title that names its chat; UiHost finds the window by it (M.ORCH-T5352). */
export const chatWindowMarker = (chatId: string): string => `[chat:${chatId}]`;

/** A chat window's first title, before its page names it. */
export const chatWindowTitle = (chatId: string): string => `MindAttic CliLite ${chatWindowMarker(chatId)}`;

/**
 * The window title for the page's own title (M.ORCH-T5516): the page's state glyph and repo, then the marker, which Main
 * always keeps so UiHost still finds the window; an empty page title keeps the first title.
 */
export const chatWindowTitleFor = (chatId: string, pageTitle: string): string =>
  pageTitle.trim() ? `${pageTitle.trim()} ${chatWindowMarker(chatId)}` : chatWindowTitle(chatId);

/** The window key a chat's window is opened under in the app's windows. */
export const chatWindowKey = (chatId: string): string => `chat:${chatId}`;

export const soloChatRoute = (chatId: string): string => `${SOLO_CHAT_ROUTE}?chat=${encodeURIComponent(chatId)}`;

const CHAT_ID = /^[A-Za-z0-9._:-]{1,100}$/;

/** The chat id in a page's location hash, or undefined when it isn't the solo-chat route. */
export function soloChatOf(hash: string): string | undefined {
  const route = hash.startsWith("#") ? hash.slice(1) : hash;
  const [path, query = ""] = route.split("?", 2);
  if (path !== SOLO_CHAT_ROUTE) return undefined;
  const chatId = new URLSearchParams(query).get("chat");
  return chatId !== null && CHAT_ID.test(chatId) ? chatId : undefined;
}

/** The distinct, well-formed chat ids in what a renderer sent, at most CHAT_WINDOWS_MAX. */
export function chatIdsOf(raw: unknown): string[] {
  if (!Array.isArray(raw)) return [];
  const ids = raw.filter((id): id is string => typeof id === "string" && CHAT_ID.test(id));
  return [...new Set(ids)].slice(0, CHAT_WINDOWS_MAX);
}
