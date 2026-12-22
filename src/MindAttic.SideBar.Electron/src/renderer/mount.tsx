import { setPlatform, type Bridge, type ShellApi } from "@mindattic/electron-react";
import {
  mountApp,
  type AppDefinition,
  type AppFrameProps,
  type MountedApp,
  type Registry,
} from "@mindattic/electron-shell";
import contract from "@mindattic/orchestrator-contract";
import { setWindowTitleShell, type WindowTitleShell } from "./hostInfo";
import { setOrchestratorNative, type OrchestratorNative } from "./native";
import { shareMenuCommands } from "./shell/menuCommands";

/** What the shell hosting the renderer gives it (M.ORCH-T4158). */
export interface OrchestratorMount {
  /** The shell's ShellApi: the window, menus, dialogs and zoom the kit's controls ask for. */
  readonly shell: ShellApi;
  /** The shell's own native calls; left out, every native capability is off. */
  readonly native?: OrchestratorNative;
  /** The shell's name in the window title and how it sets one; left out, the title stays the shell's own. */
  readonly title?: WindowTitleShell;
  /** The Bridge to UiHost over the shell's transport. Default: the kit makes one following `shell`. */
  readonly bridge?: Bridge;
  /** The hello role of the Bridge the kit makes. Ignored with `bridge`. */
  readonly role?: string;
  /** Where the app renders. Default "#root". */
  readonly root?: Element | string;
}

/** The app's modules, loaded once the shell is in place: menus.ts and others read its capabilities as they load. */
export interface OrchestratorParts {
  readonly app: AppDefinition;
  readonly frame: AppFrameProps;
  /** Runs before the app renders. */
  readonly begin: () => void;
  readonly routeDeepLinks: (registry: Registry) => unknown;
}

async function loadOrchestrator(): Promise<OrchestratorParts> {
  const [
    { app },
    { routeDeepLinks },
    { BadgedMenu },
    { beginSessionRestore, SessionRestore },
    { PhonePickers },
    { keepTabOnRightPress },
    { WindowTitle },
  ] = await Promise.all([
    import("./app/app"),
    import("./app/deepLinks"),
    import("./notices/BadgedMenu"),
    import("./SessionRestore"),
    import("./shell/PhoneLayout"),
    import("./terminal/focus"),
    import("./WindowTitle"),
  ]);
  return {
    app,
    frame: {
      title: <WindowTitle />,
      menu: <BadgedMenu />,
      actions: (
        <>
          <PhonePickers />
          <SessionRestore />
        </>
      ),
    },
    // M.ORCH-T3752: the page this machine last showed comes back first; a start link, routed after it, wins.
    begin: () => {
      beginSessionRestore();
      // In the capture phase, ahead of the kit's tab strips (the area tabs and each login's CLI tabs).
      document.addEventListener("mousedown", keepTabOnRightPress, true);
    },
    routeDeepLinks,
  };
}

/** Mounts the Orchestrator in whichever shell hosts it: Electron's entry and another shell's call this with their own. */
export async function mountOrchestrator(
  { shell, native, title, bridge, role, root = "#root" }: OrchestratorMount,
  load: () => Promise<OrchestratorParts> = loadOrchestrator,
  mount: typeof mountApp = mountApp,
): Promise<MountedApp> {
  setPlatform(shareMenuCommands(shell));
  setOrchestratorNative(native);
  setWindowTitleShell(title);
  const { app, frame, begin, routeDeepLinks } = await load();
  begin();
  const mounted = mount(app, root, {
    contract,
    ...(bridge && { bridge }),
    ...(role !== undefined && { role }),
    deepLinks: false,
    frame,
  });
  routeDeepLinks(app.registry);
  return mounted;
}
