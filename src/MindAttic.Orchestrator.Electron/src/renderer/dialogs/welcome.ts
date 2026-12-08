/** What the Welcome window reads on each Recheck (WelcomeWindow.Refresh); Core hands it over once it reads them (M.ORCH-T4058). */
export interface WelcomeStatus {
  /** The missing tools' names (SetupTools.Missing), empty when all are installed. */
  readonly missingTools: readonly string[];
  /** Whether Claude Code is among them: Sign in needs it. */
  readonly claudeMissing: boolean;
  readonly gitHubSignedIn: boolean;
  /** The workspace root, and whether it holds anything yet (WorkspaceBootstrap.IsEmpty). */
  readonly workspaceRoot: string;
  readonly workspaceEmpty: boolean;
  /** Whether any Claude account is signed in on this PC (AccountDirs.AnySignedIn). */
  readonly claudeSignedIn: boolean;
  /** The first repo's folder: the one made here, else a git repo already in the workspace; null when none. */
  readonly firstRepo: string | null;
}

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

/** Why a step's button waits: Core doesn't run the Welcome steps for Electron yet. */
export const WELCOME_TIP = "Runs in the WPF dashboard's Welcome window for now: Core doesn't run the setup steps yet (M.ORCH-T4058)";

/** The heading and intro (WelcomeWindow). */
export const welcomeHeading = "Let's get you set up";
export const welcomeIntro =
  "Orchestrator runs your Claude CLIs on this PC: its memory and CPU do the work, while you drive them from here or, " +
  "over Tailscale and Remote Desktop, from your phone (see docs/TAILSCALE.md). Missing tools install on their own; the rest is one button each.";

/** Whether a new user still has something to do: no workspace yet, or no Claude account signed in (WelcomeWindow.Needed). */
export const welcomeNeeded = (status: WelcomeStatus): boolean => status.workspaceEmpty || !status.claudeSignedIn;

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

/** One event of a workspace build: a progress line, the clone's result, the apps question's apps, or a failure. */
export type BuildEvent =
  | { readonly kind: "line"; readonly text: string }
  | { readonly kind: "cloned"; readonly cloned: number; readonly alreadyThere: number; readonly failed: readonly string[]; readonly retries: readonly string[] }
  | { readonly kind: "askApps"; readonly apps: readonly string[] }
  | { readonly kind: "appsDone"; readonly failed: readonly string[] }
  | { readonly kind: "error"; readonly message: string };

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
      return { ...state, lines: [...state.lines, event.text] };
    case "cloned": {
      const lines = [
        "",
        `Cloned ${String(event.cloned)}, ${String(event.alreadyThere)} already there, ${String(event.failed.length)} failed.`,
        ...event.failed.map((f) => `  ${f}`),
        ...(event.retries.length > 0 ? ["To retry one later:", ...event.retries.map((r) => `  ${r}`)] : []),
      ];
      return { ...state, lines: [...state.lines, ...lines], succeeded: true };
    }
    case "askApps":
      return event.apps.length > 0 ? { ...state, askApps: event.apps } : buildFinish(state);
    case "appsDone":
      return buildFinish({
        ...state,
        lines: [...state.lines, event.failed.length === 0 ? "All apps installed." : `${String(event.failed.length)} app(s) failed:`, ...event.failed.map((f) => `  ${f}`)],
      });
    case "error":
      return { ...state, lines: [...state.lines, "", event.message], working: false, askApps: null, button: "Close" };
  }
}

/** The apps question answered: yes keeps it working while they install, no finishes. */
export const buildAnswer = (state: BuildState, yes: boolean): BuildState =>
  yes ? { ...state, askApps: null, lines: [...state.lines, ""] } : buildFinish(state);

function buildFinish(state: BuildState): BuildState {
  return { ...state, working: false, askApps: null, button: state.succeeded ? "Open the dashboard" : "Close" };
}
