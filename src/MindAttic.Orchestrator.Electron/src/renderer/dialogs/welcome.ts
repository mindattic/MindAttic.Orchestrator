import type { EventOf, StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** UiHost's `welcome` state: what the Welcome reads on each Recheck, what the last step said and whether one runs (Core's WelcomeModel). */
export type WelcomeSlice = StateOf<typeof contract, "welcome">;
/** The slice's status (WelcomeWindow.Refresh): the missing tools, the sign-ins, the workspace and the first repo. */
export type WelcomeStatus = WelcomeSlice["status"];

export type WelcomeStepId = "tools" | "claude" | "github" | "workspace" | "firstRepo";

/** One step's card: its title, done or to do, what it means now, its button and whether that can run. */
export interface WelcomeStep {
  readonly id: WelcomeStepId;
  readonly title: string;
  readonly done: boolean;
  readonly detail: string;
  readonly action: string;
  readonly enabled: boolean;
}

/** What a step says when its command answers false: another step holds the Welcome. */
export const STEP_RUNNING = "Another step is still running.";

/** The heading and intro (WelcomeWindow). */
export const welcomeHeading = "Let's get you set up";
export const welcomeIntro =
  "Orchestrator runs your Claude CLIs on this PC: its memory and CPU do the work, while you drive them from here or, " +
  "over Tailscale and Remote Desktop, from your phone (see docs/TAILSCALE.md). Missing tools install on their own; the rest is one button each.";

/**
 * Whether the Welcome is up: it opens at the first read of the slice that says a new user still has something to do, and stays
 * until it is closed, so finishing the last step leaves Open the dashboard to click. `open` is undefined before that first read.
 */
export const welcomeOpens = (open: boolean | undefined, slice: WelcomeSlice | undefined): boolean | undefined =>
  open ?? (slice ? slice.needed : undefined);

/** The steps in the order a new user meets them (M.ORCH-T1558), each as WelcomeWindow.Refresh shows it; none runs while `busy`. */
export function welcomeSteps(status: WelcomeStatus, busy: boolean): WelcomeStep[] {
  const tools = status.missingTools.length === 0;
  const workspace = !status.workspaceEmpty;
  return [
    {
      id: "tools",
      title: "1. Tools",
      done: tools,
      detail: tools
        ? "git, the GitHub CLI, Claude Code, Python and the .NET 10 runtimes are installed."
        : `Missing: ${status.missingTools.join(", ")}. Installs them with winget and Claude Code's own installer.`,
      action: "Install missing tools",
      enabled: !busy,
    },
    {
      id: "claude",
      title: "2. Claude Team account",
      done: status.claudeSignedIn,
      detail: status.claudeSignedIn
        ? "A Claude account is signed in. Add more from the dashboard's Logins."
        : "Your Claude account's email (a MindAttic Claude Team seat works as is), then Sign in: the browser asks you to confirm.",
      action: "Sign in",
      enabled: !busy && !status.claudeMissing,
    },
    {
      id: "github",
      title: "3. GitHub",
      done: status.gitHubSignedIn,
      detail: status.gitHubSignedIn
        ? "Signed in to GitHub: the workspace's repos clone and push as you."
        : "Sign in to GitHub in your browser, so your repos clone and your CLIs can push.",
      action: "Connect GitHub",
      enabled: !busy,
    },
    {
      id: "workspace",
      title: "4. Workspace",
      done: workspace,
      detail: workspace
        ? `Workspace: ${status.workspaceRoot}`
        : "The folder your repos live in. Start an empty one and clone your own repos into it; or clone MindAttic's workspace (its owner must give your GitHub account access to the private mindattic/codex-standard), or point at a folder already on this PC.",
      action: "Start an empty one",
      enabled: !busy,
    },
    {
      id: "firstRepo",
      title: "5. Your first repo",
      done: status.firstRepo !== null,
      detail:
        status.firstRepo !== null
          ? `Your repo: ${status.firstRepo}. Drag your code into that folder, then type /commit in its CLI on the dashboard, and you're all set.`
          : "A repo on your GitHub, cloned into the workspace with a Hello World first commit on main. Then you drop your code into it.",
      action: "Create repo",
      enabled: !busy && status.gitHubSignedIn && workspace,
    },
  ];
}

/** The close button's label: the dashboard once there's a workspace and a login, else Skip for now. */
export const welcomeCloseLabel = (status: WelcomeStatus): string =>
  !status.workspaceEmpty && status.claudeSignedIn ? "Open the dashboard" : "Skip for now";

/** GitHub's own rule for a repo's name: letters, digits, '.', '-', '_', at most 100 (WelcomeWindow.IsRepoName). */
export const isRepoName = (name: string): boolean => name.length > 0 && name.length <= 100 && name !== "." && name !== ".." && /^[A-Za-z0-9._-]+$/.test(name);

/** The folder picker's title for Start an empty one. */
export const workspacePickerTitle = "MindAttic Orchestrator: choose or create a folder to hold your repos";

/** MindAttic's, or one already here…: the question (App.EnsureWorkspace) and each answer's folder picker. */
export const workspaceChoiceTitle = "There's no MindAttic workspace on this machine yet.";
export const workspaceChoiceBuild = "Build one: pick an empty folder and every repo is cloned into it from GitHub.";
export const workspaceChoiceUse = "Or point at a workspace folder that's already here.";
export const buildPickerTitle = "MindAttic Orchestrator: choose an empty folder for the workspace";
export const usePickerTitle = "MindAttic Orchestrator: choose the folder that holds all your repos";

/** One welcome.build event of a workspace build: a progress line, the clone's result, the apps question's apps, or a failure. */
export type BuildEvent = EventOf<typeof contract, "welcome.build">;

/** What the Build Workspace window shows: its log, whether it still works, the apps question, and the button. */
export interface BuildState {
  readonly lines: readonly string[];
  readonly working: boolean;
  readonly succeeded: boolean;
  readonly askApps: readonly string[] | null;
  readonly button: string;
}

export const buildStart: BuildState = { lines: [], working: true, succeeded: false, askApps: null, button: "Working…" };

/** The Build Workspace window's title and header (BuildWorkspaceWindow). */
export const buildTitle = "Building the MindAttic workspace";
export const buildHeader = (folder: string): string => `Cloning into ${folder}`;

/** The apps question's title. */
export const askAppsTitle = (apps: readonly string[]): string => `Also install the ${String(apps.length)} apps that have a deploy script?`;

/** `state` after `event`, as BuildWorkspaceWindow.BuildAsync writes its log. The clone's result is success: the repos are there. */
export function buildReduce(state: BuildState, event: BuildEvent): BuildState {
  switch (event.kind) {
    case "line":
      return { ...state, lines: [...state.lines, event.text ?? ""] };
    case "cloned": {
      const failed = event.failed ?? [];
      const retries = event.retries ?? [];
      const lines = [
        "",
        `Cloned ${String(event.cloned)}, ${String(event.alreadyThere)} already there, ${String(failed.length)} failed.`,
        ...failed.map((f) => `  ${f}`),
        ...(retries.length > 0 ? ["To retry one later:", ...retries.map((r) => `  ${r}`)] : []),
      ];
      return { ...state, lines: [...state.lines, ...lines], succeeded: true };
    }
    case "askApps": {
      const apps = event.apps ?? [];
      return apps.length > 0 ? { ...state, askApps: apps } : buildFinish(state);
    }
    case "appsDone": {
      const failed = event.failed ?? [];
      return buildFinish({
        ...state,
        lines: [...state.lines, failed.length === 0 ? "All apps installed." : `${String(failed.length)} app(s) failed:`, ...failed.map((f) => `  ${f}`)],
      });
    }
    case "error":
      return { ...state, lines: [...state.lines, "", event.message ?? ""], working: false, askApps: null, button: "Close" };
  }
}

/** A build that never started: the command answered false, so the window says why and closes. */
export const buildRefused = (state: BuildState): BuildState =>
  buildReduce(state, { kind: "error", cloned: 0, alreadyThere: 0, message: STEP_RUNNING });

/**
 * `state` once Core's build has ended (the slice's busy is off): a build that cloned and isn't asking is done, since Core
 * asks about apps only when there are some. Before the clone's result it is left alone: the build may not have started.
 */
export const buildSettle = (state: BuildState, busy: boolean): BuildState =>
  !busy && state.working && state.succeeded && !state.askApps ? buildFinish(state) : state;

/** The apps question answered: yes keeps it working while they install, no finishes. */
export const buildAnswer = (state: BuildState, yes: boolean): BuildState =>
  yes ? { ...state, askApps: null, lines: [...state.lines, ""] } : buildFinish(state);

function buildFinish(state: BuildState): BuildState {
  return { ...state, working: false, askApps: null, button: state.succeeded ? "Open the dashboard" : "Close" };
}
