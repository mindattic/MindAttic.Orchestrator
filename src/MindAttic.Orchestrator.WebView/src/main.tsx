import "@mindattic/electron-react/styles.css";
import "@mindattic/electron-shell/styles.css";
import "../../MindAttic.Orchestrator.Electron/src/renderer/theme/orchestrator.css";
import { createBridge } from "@mindattic/electron-react";
import { invokeApp, setWindowTitle, webview2Shell } from "@mindattic/webview2-shell";
import { mountOrchestrator } from "../../MindAttic.Orchestrator.Electron/src/renderer/mount";
import { setOrchestratorNative } from "../../MindAttic.Orchestrator.Electron/src/renderer/native";
import { webviewBridgeFor } from "./webviewBridge";
import { webviewNative } from "./webviewNative";
import { webviewOpenStream } from "./webviewStreams";
import { webviewTransport } from "./webviewTransport";

// The WebView2 entry (M.ORCH-T4585): the same renderer as Electron's main.tsx and the Tauri entry, embedded by the WPF
// shell and the MAUI app, with the WebView2 kit's ShellApi and the Bridge through the host's relay, which holds UiHost's
// token. The terminal page opens its stream with window.mindattic.openStream and the chat pages reach ChatHost through
// window.mindattic.bridgeFor("chat") (M.ORCH-T4719), both answered by the host here.
(
  globalThis as {
    mindattic?: { readonly openStream: typeof webviewOpenStream; readonly bridgeFor: typeof webviewBridgeFor };
  }
).mindattic = { openStream: webviewOpenStream, bridgeFor: webviewBridgeFor };
const shell = await webview2Shell();
void mountOrchestrator({
  shell,
  native: await webviewNative(setOrchestratorNative),
  // The host names itself (WPF or MAUI) in the title, as the Tauri entry passes Tauri.
  title: { platform: await invokeApp<string>("platform"), apply: (title) => void setWindowTitle(title) },
  bridge: createBridge({ transport: webviewTransport(), role: "webview2" }),
});
