import type { TreeNode } from "@mindattic/electron-react";
import { loginProblem, type LoginCard, type NewCliParams, type RepoTile } from "./newCli";

/** The General Prompt root's key: checkable like a project, never one itself. */
export const generalPromptKey = "general-prompt";

const dividerKey = "general-prompt-divider";

/** Why General Prompt waits: only WPF runs cmd.project.open with no repo so far (M.ORCH-T4053). */
export const GENERAL_PROMPT_TIP =
  "Runs in the WPF dashboard for now: Core doesn't open the General Prompt yet (M.ORCH-T4053)";

/** Why Refresh projects waits: only WPF runs cmd.projects.refresh so far (M.ORCH-T4053). */
export const REFRESH_TIP = "Runs in the WPF dashboard for now: Core doesn't reread the roster yet (M.ORCH-T4053)";

/** Why Discover projects waits: no contract command lists or adds unregistered repos yet (M.ORCH-T4054). */
export const DISCOVER_TIP = "Waits for Core to list and add unregistered repos (M.ORCH-T4054)";

/** A filter narrows the list from this many characters (OpenProjectWindow.FillProjects). */
export const FILTER_MIN = 3;

/** The repos `filter` keeps: 3+ characters is a case-insensitive Contains on the name; fewer keeps them all. */
export function filterRepos(repos: readonly RepoTile[], filter: string): readonly RepoTile[] {
  const text = filter.trim().toLowerCase();
  return text.length >= FILTER_MIN ? repos.filter((r) => r.name.toLowerCase().includes(text)) : repos;
}

/** The tree's roots: General Prompt, a divider, then `projects` (the repos grouped by ".", MaTreeNode.GroupByDelimiter). */
export const openProjectNodes = (projects: readonly TreeNode<RepoTile>[]): TreeNode<RepoTile>[] => [
  { key: generalPromptKey, label: "General Prompt", disabled: true },
  { key: dividerKey, label: "", divider: true },
  ...projects,
];

/** Every group's key, so the tree opens fully expanded as WPF's does. */
export function groupKeys<T>(nodes: readonly TreeNode<T>[]): Set<string> {
  const keys = new Set<string>();
  const walk = (list: readonly TreeNode<T>[]) => {
    for (const node of list) {
      if (node.children) {
        keys.add(node.key);
        walk(node.children);
      }
    }
  };
  walk(nodes);
  return keys;
}

/** The ticked repos in the roster's order; a tick on a repo the filter hides still counts. */
export const pickedRepos = (repos: readonly RepoTile[], checked: ReadonlySet<string>): RepoTile[] =>
  repos.filter((r) => checked.has(r.name));

/** Why Open Project can't open on `login`, or undefined when it can (OpenProjectMenuItem: signed in and not locked). */
export const openProblem = (login: LoginCard | undefined): string | undefined =>
  login ? loginProblem(login) : "No login is signed in on this machine.";

/** cmd.cli.new's params for opening `repo` on `login`: Claude, a terminal, as the Open Project window's Add does. */
export const openProjectParams = (login: string, repo: RepoTile): NewCliParams => ({ login, repo: repo.name });

/** The window's hint (OpenProjectWindow), naming the login when known. */
export const openProjectHint = (name?: string): string => `Tick what to open for ${name ?? "this login"}, then Add.`;

/** What the list says when it shows nothing (ProjectRoster.EmptyReason, else the filter's miss). */
export const emptyText = (all: number): string =>
  all === 0 ? "No repos are known yet." : "No repo matches that filter";

/** A discovered repo (ProjectDiscovery's DiscoveredRepo). */
export interface DiscoveredRepo {
  readonly name: string;
  readonly path: string;
}

/** Discover Projects' header (DiscoverProjectsWindow). */
export const discoverHeader = (count: number): string =>
  `${String(count)} git repo${count === 1 ? "" : "s"} under the workspace root aren't on the roster yet. Pick which to add.`;

/** Discover Projects' Add label: "Add", or "Add N project(s)". */
export const discoverAddLabel = (picked: number): string =>
  picked === 0 ? "Add" : `Add ${String(picked)} project${picked === 1 ? "" : "s"}`;
