import { isTrustedSender, type MindAtticApp } from "@mindattic/electron-main";
import { ipcMain } from "electron";
import {
  CHAT_WINDOW_OPEN_CHANNEL,
  chatIdsOf,
  chatWindowKey,
  chatWindowTitle,
  chatWindowTitleFor,
  soloChatRoute,
  type ChatWindowHandle,
} from "../shared/chatWindow";
import { windowHandleText } from "../shared/windowHandle";

/** A chat window's first size; the app's window state keeps where the user moved it after. */
const CHAT_WINDOW_SIZE = { width: 760, height: 900 };

// M.ORCH-T5351: each CliLite chat in its own window, one per chat id, opened on the solo-chat route through the app's
// windows so it gets the Bridge relays and its saved place. Its title carries the chat id and is kept, so UiHost can find it.
export function installChatWindows(app: MindAtticApp): void {
  const open = (chatId: string): ChatWindowHandle => {
    const key = chatWindowKey(chatId);
    const fresh = !app.windows.get(key);
    const window = app.windows.open(key, { route: soloChatRoute(chatId), ...CHAT_WINDOW_SIZE });
    if (fresh) {
      const title = chatWindowTitle(chatId);
      window.setTitle(title);
      // The page names the window with its state and repo (M.ORCH-T5516); the marker is always kept after it.
      window.on("page-title-updated", (e, pageTitle) => {
        e.preventDefault();
        window.setTitle(chatWindowTitleFor(chatId, pageTitle));
      });
    }
    return { chatId, handle: windowHandleText(window.getNativeWindowHandle()) ?? null };
  };

  ipcMain.handle(CHAT_WINDOW_OPEN_CHANNEL, (event, raw: unknown): ChatWindowHandle[] =>
    isTrustedSender(event, app.origin) ? chatIdsOf(raw).map(open) : [],
  );
}
