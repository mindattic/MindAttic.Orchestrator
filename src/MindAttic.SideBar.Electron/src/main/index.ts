import { spawn } from "node:child_process";
import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join, sep } from "node:path";
import { createApp, discoveryFolder, isTrustedSender } from "@mindattic/electron-main";
import { app as electronApp, ipcMain, screen, shell } from "electron";
import { ADMIN_SHELL_CHANNEL, adminShellCommand } from "../shared/adminShell";
import { APP_BUILD_CHANNEL, APP_EXIT_CHANNEL, appBuildOf } from "../shared/appBuild";
import { DEEP_LINK_SCHEME, DEFAULT_UI_ENV, isElectronDefaultUi } from "../shared/deeplink";
import { DOCK_LEFT_CHANNEL, dockLeftBounds } from "../shared/dock";
import { SLIDE_SETTINGS_GET_CHANNEL, SLIDE_SETTINGS_SET_CHANNEL, slideSettingsChange } from "../shared/slide";
import { readSlideSettings, writeSlideSettings } from "./slideSettings";
import { carryOutInstruction, HOST_INSTRUCTION_CHANNEL, type HostActions } from "../shared/hostInstruction";
import { PEER_CHAT_PATH, PEER_CHAT_STREAM, peerChatFirstFrame } from "../shared/peerChatWire";
import { TERM_PATH, TERM_STREAM, termFirstFrame } from "../shared/termWire";
import { parseSchemes, TERMINAL_SCHEMES_CHANNEL, WT_SETTINGS_PATHS } from "../shared/terminalScheme";
import { CAPTURE_WINDOW_CHANNEL, framePng } from "../shared/timelapse";
import { WINDOW_HANDLE_CHANNEL, windowHandleText } from "../shared/windowHandle";
import { chatHostEndpoint } from "./chatHost";
import { dataFolder, discoveryAppName, engineProduct, orchestratorExe } from "./dataFolder";
import { installArrangePicker } from "./arrangePicker";
import { installRendererRecovery } from "./rendererRecovery";
import { installSlide, slideModeOn } from "./slide";
import { installTray } from "./tray";
import { helmStateMoves, moveHelmState } from "./migrateHelm";

// M.ORCH-T4810: a "*" folder in a path stands for each folder there, the most recently written first, as the Tauri kit's
// dev_path does (M.COMP-T669); a path whose "*" matches nothing is kept so the not-found error still names it.
function expandWildcard(path: string): string[] {
  const at = path.indexOf(`${sep}*${sep}`);
  if (at < 0) return [path];
  const folder = path.slice(0, at);
  const rest = path.slice(at + 3);
  const folders = existsSync(folder)
    ? readdirSync(folder, { withFileTypes: true })
        .filter((entry) => entry.isDirectory())
        .map((entry) => join(folder, entry.name))
        .sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs)
    : [];
  return folders.length === 0 ? [path] : folders.flatMap((found) => expandWildcard(join(found, rest)));
}

// M.ORCH-T3650: UiHost is reused from its discovery file when its hello answers, else started detached; it outlives
// this app (UiHost exits itself after UiHostIdleExitMinutes with no client), and the kit restarts it with backoff.
// M.ORCH-T4019: the kit finds the exe: MINDATTIC_UIHOST_EXE alone when set, else the installed <app>/../UiHost, the
// release's resources/backend, then (unpackaged only) UiHost's bin, Debug first under dev and Release first otherwise.
// M.ORCH-T4973: Electron's userData is named after productName, "MindAttic SideBar": the UI keeps its own Chromium profile (local
// storage, window state) and never opens or moves the Orchestrator's Electron's "MindAttic Orchestrator" one, which may be running.

// M.ORCH-T4950, M.ORCH-T4973: the Orchestrator is the engine and this dashboard one more window on its UiHost and ChatHost: the
// running ones are reused from the discovery files they write under the Orchestrator's names, and when none runs the
// Orchestrator's installed exes are started first, so two UiHosts never restore the same tabs, claim viewer slots, mark
// UiHostAlive or link ChatHost twice.
// M.ORCH-T5145: the page's accessibility tree is always on, so Windows UI Automation (screen readers, and the real-input UI
// tests in tests/ui through Auto.WindowsNav) sees every control by its accessible name. Chromium otherwise exposes only empty
// panes until an assistive tool asks for it.
// Helm is SideBar now (M.ORCH-T5258): its saved state comes along at the first start, before anything reads it.
moveHelmState(helmStateMoves(electronApp.getPath("appData"), process.env.LOCALAPPDATA));
electronApp.commandLine.appendSwitch("force-renderer-accessibility");
void electronApp.whenReady().then(() => {
  electronApp.setAccessibilitySupportEnabled(true);
});

const orchestratorPart = (part: string): string[] =>
  electronApp.isPackaged ? [orchestratorExe(dirname(process.execPath), part)] : [];

void createApp({
  name: "sidebar",
  title: "MindAttic SideBar",
  protocol: DEEP_LINK_SCHEME,
  // M.ORCH-T4033: links always route, but launching one opens this app only while it is the default UI (off by default,
  // so WPF keeps them until the cut-over sets the variable).
  registerProtocol: () => isElectronDefaultUi(process.env[DEFAULT_UI_ENV]),
  bridgeRole: "electron",
  // M.ORCH-T4636: the renderer draws its own title bar with the menus and window buttons, as in the WPF shell, MAUI and
  // Tauri; with the native frame too, Electron showed two title bars and two menu bars.
  window: { frameless: true },
  // M.ORCH-T3729: the terminal page copies a selection and pastes with Shift+Insert. M.ORCH-T5123: the page's own
  // notifications, so a CLI waiting on you is announced while SideBar is hidden; the kit allows them from SideBar's page only.
  permissions: ["clipboard-read", "clipboard-sanitized-write", "notifications"],
  // M.ORCH-T4295: the kit makes its MenuHost, which takes the shell's setMenus, only when a model is given; the
  // menus themselves come from the renderer and the tray is installTray's.
  menus: {},
  // The UI's own log stays SideBar's; the backend's appName below is the engine's, so its exe is MindAttic.Orchestrator.UiHost.
  logName: "MindAttic.SideBar",
  backend: {
    appName: engineProduct,
    // M.ORCH-T4291: UiHost writes uihost.json under its own app name (UiHostOptions.AppName), not this one.
    discoveryFolder: discoveryFolder(discoveryAppName()),
    exeEnv: "MINDATTIC_UIHOST_EXE",
    installFolder: "UiHost",
    // M.ORCH-T4001: off Windows the exe has no .exe and the app bundle's resources come first.
    // M.ORCH-T4810: the dev build is whichever folder under bin/{configuration} holds the exe, the newest first.
    devPath:
      process.platform === "win32"
        ? "../MindAttic.SideBar.UiHost/bin/{configuration}/*/MindAttic.Orchestrator.UiHost.exe"
        : "../MindAttic.SideBar.UiHost/bin/{configuration}/*/MindAttic.Orchestrator.UiHost",
    locate: (candidates: readonly string[]) =>
      [
        ...orchestratorPart("UiHost"),
        ...(process.platform === "win32"
          ? candidates
          : [
              ...candidates.filter((c) => c.startsWith(process.resourcesPath)),
              ...candidates.filter((c) => !c.startsWith(process.resourcesPath)),
            ]),
      ].flatMap(expandWildcard),
    outlivesUi: true,
    // M.ORCH-T4635: the first start after an install took 19 s, and the kit's 20 s default then gave up for good (it does
    // not retry a failed first start), so Electron started alone never connected.
    discoveryTimeoutMs: 90_000,
  },
  // M.ORCH-T4928: a link in a CLI's output (or a chat) opens in the default browser; nothing else leaves the app.
  externalLinks: ["https:", "http:"],
  // M.ORCH-T4680: ChatHost, found from its chathost.json beside uihost.json or started detached; the renderer reaches it
  // with bridgeFor("chat").
  // M.ORCH-T4001: chathost.json is in ChatHost's data folder, which on Linux is lower case unlike UiHost's.
  backends: { chat: { endpoint: chatHostEndpoint(dataFolder(), orchestratorPart("ChatHost")) } },
  // M.ORCH-T4042: each terminal page's /term socket, opened by Main with the launch token (the kit's stream relay).
  // M.ORCH-T4785: a peer's chat page, UiHost's /peer-chat relay opened the same way with the machine and chat in the first frame.
  streams: {
    [TERM_STREAM]: { path: TERM_PATH, firstFrame: termFirstFrame },
    [PEER_CHAT_STREAM]: { path: PEER_CHAT_PATH, firstFrame: peerChatFirstFrame },
  },
}).then((app) => {
  if (!app) return;
  // M.ORCH-T3751: the tray with WPF's menu; closing or minimizing the window hides it there.
  installTray(app);
  // M.ORCH-T5460: a renderer that dies (out of memory) is loaded again, rather than leaving a blank window for good.
  const recovery = installRendererRecovery(() => app.mainWindow, app.logger);
  // M.ORCH-T5117: the window waits off screen and slides in from the left edge (a 500 ms rest on its leftmost column).
  const slider = slideModeOn() ? installSlide(() => app.mainWindow, recovery.reloadIfCrashed) : undefined;
  // M.ORCH-T5216: the Arrange picker's own window over everything; a click elsewhere that leaves SideBar slides the sidebar away.
  installArrangePicker(app, () => slider?.focusLeft());
  // M.ORCH-T4031: the HostInstruction a cmd.* returns, handed over by the renderer's carryOut.
  const actions: HostActions = {
    openPath: (path) => shell.openPath(path),
    showItemInFolder: (path) => {
      shell.showItemInFolder(path);
    },
    start: (program, args) => {
      if (!existsSync(program))
        throw new Error(`Tickets Desktop not found at ${program} (run MindAttic.Tickets/run.ps1).`);
      // Answers once it started or failed to (bughunt M.ORCH-T5465): an unheard spawn 'error' (the exe locked by a redeploy)
      // was an uncaught exception in Main, and the instruction had already said it was done.
      return new Promise<void>((resolve, reject) => {
        const child = spawn(program, args, { detached: true, stdio: "ignore" });
        child.once("error", reject);
        child.once("spawn", () => {
          child.unref();
          resolve();
        });
      });
    },
  };
  ipcMain.handle(HOST_INSTRUCTION_CHANNEL, async (event, raw: unknown) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    const error = await carryOutInstruction(raw, actions);
    if (error) app.logger.warn("hostInstruction", `A host instruction wasn't carried out: ${error}`);
    return error ?? null;
  });
  // M.ORCH-T4066: the renderer hands this to cmd.desktop.pin, so Core keeps the window on Desktop 1 as WPF's DesktopPinWatcher does.
  ipcMain.handle(WINDOW_HANDLE_CHANNEL, (event) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    return windowHandleText(app.mainWindow?.getNativeWindowHandle()) ?? null;
  });
  // M.ORCH-T4068: the timelapse frame, captured from the page so a minimised or covered window still captures and nothing flashes.
  ipcMain.handle(CAPTURE_WINDOW_CHANNEL, async (event) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    const image = await app.mainWindow?.webContents.capturePage(undefined, { stayHidden: true });
    return framePng(image && !image.isEmpty() ? image.toPNG() : undefined) ?? null;
  });
  // M.ORCH-T3747: Shells > Command Prompt or PowerShell (Admin), elevated through UAC in the workspace root.
  ipcMain.handle(ADMIN_SHELL_CHANNEL, (event, exe: unknown, root: unknown) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    const command = adminShellCommand(exe, root);
    if (!command) return "Only Command Prompt or PowerShell, in a whole folder path, can be started.";
    spawn("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", command], {
      detached: true,
      stdio: "ignore",
      windowsHide: true,
    })
      .on("error", (error) => {
        app.logger.warn("adminShell", `The admin shell didn't start: ${error.message}`);
      })
      .unref();
    return null;
  });
  // M.ORCH-T4566: About's own vN and build, which differ from UiHost's when only one of them was reinstalled.
  ipcMain.handle(APP_BUILD_CHANNEL, (event) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    return appBuildOf(electronApp.getVersion(), electronApp.isPackaged);
  });
  // M.ORCH-T5300: the version label's Exit quits SideBar entirely; the tray's before-quit lets the window close instead of hiding.
  ipcMain.handle(APP_EXIT_CHANNEL, (event) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    electronApp.quit();
  });
  // M.ORCH-T5113: docked to its screen's left edge, full height; the kit saves the bounds, so it opens there next time, and a
  // CLI's window brought forward from the sidebar takes the rest of the screen (CliWindows.BesideSideBar).
  ipcMain.handle(DOCK_LEFT_CHANNEL, (event) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    const window = app.mainWindow;
    if (!window) return;
    if (window.isMaximized()) window.unmaximize();
    if (window.isMinimized()) window.restore();
    const current = window.getBounds();
    window.setBounds(dockLeftBounds(screen.getDisplayMatching(current).workArea, current));
    window.show();
  });
  // M.ORCH-T5128: the sidebar's Slide-in settings read and write slide.json here; the slide-in and the tray pick the change up
  // from the file, as they do a hand edit.
  ipcMain.handle(SLIDE_SETTINGS_GET_CHANNEL, (event) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    return readSlideSettings();
  });
  ipcMain.handle(SLIDE_SETTINGS_SET_CHANNEL, (event, raw: unknown) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    // Wrongly typed fields are left out rather than reset, and a hotkey the other one holds isn't taken (review fix).
    return writeSlideSettings(slideSettingsChange(readSlideSettings(), raw));
  });
  // M.ORCH-T5028: Windows Terminal's colour schemes, so a CLIProxy draws in its repo's MindAttic-<repo> scheme.
  ipcMain.handle(TERMINAL_SCHEMES_CHANNEL, (event) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    const local = process.env.LOCALAPPDATA;
    if (!local) return [];
    const path = WT_SETTINGS_PATHS.map((parts) => join(local, ...parts)).find((candidate) => existsSync(candidate));
    try {
      return path ? parseSchemes(readFileSync(path, "utf8")) : [];
    } catch {
      return [];
    }
  });
});
