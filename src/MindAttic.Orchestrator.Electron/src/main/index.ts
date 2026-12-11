import { spawn } from "node:child_process";
import { existsSync, readdirSync, statSync } from "node:fs";
import { join, sep } from "node:path";
import { createApp, discoveryFolder, isTrustedSender } from "@mindattic/electron-main";
import { app as electronApp, ipcMain, shell } from "electron";
import { ADMIN_SHELL_CHANNEL, adminShellCommand } from "../shared/adminShell";
import { APP_BUILD_CHANNEL, appBuildOf } from "../shared/appBuild";
import { DEFAULT_UI_ENV, isElectronDefaultUi } from "../shared/deeplink";
import { carryOutInstruction, HOST_INSTRUCTION_CHANNEL, type HostActions } from "../shared/hostInstruction";
import { PEER_CHAT_PATH, PEER_CHAT_STREAM, peerChatFirstFrame } from "../shared/peerChatWire";
import { TERM_PATH, TERM_STREAM, termFirstFrame } from "../shared/termWire";
import { CAPTURE_WINDOW_CHANNEL, framePng } from "../shared/timelapse";
import { WINDOW_HANDLE_CHANNEL, windowHandleText } from "../shared/windowHandle";
import { chatHostEndpoint } from "./chatHost";
import { dataFolder } from "./dataFolder";
import { installTray } from "./tray";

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
void createApp({
  name: "orchestrator",
  title: "MindAttic Orchestrator",
  protocol: "orchestrator",
  // M.ORCH-T4033: links always route, but launching one opens this app only while it is the default UI (off by default,
  // so WPF keeps them until the cut-over sets the variable).
  registerProtocol: () => isElectronDefaultUi(process.env[DEFAULT_UI_ENV]),
  bridgeRole: "electron",
  // M.ORCH-T4636: the renderer draws its own title bar with the menus and window buttons, as in the WPF shell, MAUI and
  // Tauri; with the native frame too, Electron showed two title bars and two menu bars.
  window: { frameless: true },
  // M.ORCH-T3729: the terminal page copies a selection and pastes with Shift+Insert.
  permissions: ["clipboard-read", "clipboard-sanitized-write"],
  // M.ORCH-T4295: the kit makes its MenuHost, which takes the shell's setMenus, only when a model is given; the
  // menus themselves come from the renderer and the tray is installTray's.
  menus: {},
  backend: {
    appName: "MindAttic.Orchestrator",
    // M.ORCH-T4291: UiHost writes uihost.json under its own app name (UiHostOptions.AppName), not this one.
    discoveryFolder: discoveryFolder("Orchestrator"),
    exeEnv: "MINDATTIC_UIHOST_EXE",
    installFolder: "UiHost",
    // M.ORCH-T4001: off Windows the exe has no .exe and the app bundle's resources come first.
    // M.ORCH-T4810: the dev build is whichever folder under bin/{configuration} holds the exe, the newest first.
    devPath:
      process.platform === "win32"
        ? "../MindAttic.Orchestrator.UiHost/bin/{configuration}/*/MindAttic.Orchestrator.UiHost.exe"
        : "../MindAttic.Orchestrator.UiHost/bin/{configuration}/*/MindAttic.Orchestrator.UiHost",
    locate: (candidates: readonly string[]) =>
      (process.platform === "win32"
        ? candidates
        : [
            ...candidates.filter((c) => c.startsWith(process.resourcesPath)),
            ...candidates.filter((c) => !c.startsWith(process.resourcesPath)),
          ]
      ).flatMap(expandWildcard),
    outlivesUi: true,
    // M.ORCH-T4635: the first start after an install took 19 s, and the kit's 20 s default then gave up for good (it does
    // not retry a failed first start), so Electron started alone never connected.
    discoveryTimeoutMs: 90_000,
  },
  // M.ORCH-T4680: ChatHost, found from its chathost.json beside uihost.json or started detached; the renderer reaches it
  // with bridgeFor("chat").
  // M.ORCH-T4001: chathost.json is in ChatHost's data folder, which on Linux is lower case unlike UiHost's.
  backends: { chat: { endpoint: chatHostEndpoint(dataFolder()) } },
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
  // M.ORCH-T4031: the HostInstruction a cmd.* returns, handed over by the renderer's carryOut.
  const actions: HostActions = {
    openPath: (path) => shell.openPath(path),
    showItemInFolder: (path) => {
      shell.showItemInFolder(path);
    },
    start: (program, args) => {
      if (!existsSync(program))
        throw new Error(`Tickets Desktop not found at ${program} (run MindAttic.Tickets/run.ps1).`);
      spawn(program, args, { detached: true, stdio: "ignore" }).unref();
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
    }).unref();
    return null;
  });
  // M.ORCH-T4566: About's own vN and build, which differ from UiHost's when only one of them was reinstalled.
  ipcMain.handle(APP_BUILD_CHANNEL, (event) => {
    if (!isTrustedSender(event, app.origin)) throw new Error("This IPC call is not allowed from this frame.");
    return appBuildOf(electronApp.getVersion(), electronApp.isPackaged);
  });
});
