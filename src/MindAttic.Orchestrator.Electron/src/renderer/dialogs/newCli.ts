import type { ParamsOf, ResultOf, StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import type { HostShell } from "../hostInfo";

export type LoginCard = StateOf<typeof contract, "logins">["logins"][number];
export type RepoTile = StateOf<typeof contract, "repos">["repos"][number];
export type CliProvider = ResultOf<typeof contract, "cmd.cli.providers">[number];
export type NewCliParams = ParamsOf<typeof contract, "cmd.cli.new">;
export type CliPageKind = NonNullable<NewCliParams["kind"]>;
export type MeshMachine = StateOf<typeof contract, "sidebar">["machines"][number];
export type PeerLogin = MeshMachine["logins"][number];
export type ChatRow = StateOf<typeof contract, "chats">["chats"][number];

/** The API key's person (Core's ApiKeyPerson.Email): offered, never picked for anyone. */
export const apiKeyEmail = "api-key@mindattic.vault";

export const isApiKey = (email: string): boolean => email.toLowerCase() === apiKeyEmail;

/** The provider a CLI runs when none is picked, and the only one that opens as a chat. */
export const claude = "Claude";

export const supportsChat = (provider: string): boolean => provider.toLowerCase() === claude.toLowerCase();

/** What the dialog holds; `model` "" is the provider's own default. */
export interface NewCliForm {
  readonly login: string;
  readonly provider: string;
  readonly model: string;
  readonly repo: string;
  readonly kind: CliPageKind;
  readonly elevated: boolean;
  /** Another mesh machine's node id to start it on (its gateway starts it, M.ORCH-T4038); absent for this machine. */
  readonly machine?: string;
  /** A TermHost shell started in place of a provider (M.ORCH-T4663): this machine only, on no login. */
  readonly shell?: HostShell;
}

/** The other mesh machines a CLI can start on: the sidebar's online ones that aren't this machine. */
export const peerMachines = (machines: readonly MeshMachine[]): MeshMachine[] =>
  machines.filter((m) => !m.isThis && m.online);

/** Why a peer's login can't start a CLI there, or undefined when it can. */
export function peerLoginProblem(login: PeerLogin, machine: MeshMachine): string | undefined {
  if (!login.signedInThere) return `${login.name} isn't signed in on ${machine.name}.`;
  if (login.locked) return `${login.name} is locked.`;
  return undefined;
}

/** The login a peer starts on: `preferred` when it can start one there, else its first person who can. Never the API key. */
export function defaultPeerLogin(machine: MeshMachine, preferred?: string): string {
  const usable = machine.logins.filter((l) => !isApiKey(l.email) && peerLoginProblem(l, machine) === undefined);
  const wanted = preferred ? usable.find((l) => l.email.toLowerCase() === preferred.toLowerCase()) : undefined;
  return (wanted ?? usable[0])?.email ?? "";
}

/** Why Start can't run on peer `machine` with these picks, else undefined: the peer's own Core checks its guards again. */
export function peerFormProblem(form: NewCliForm, machine: MeshMachine): string | undefined {
  const login = machine.logins.find((l) => l.email === form.login);
  if (!login) return `Pick a login signed in on ${machine.name}.`;
  const why = peerLoginProblem(login, machine);
  if (why) return why;
  if (form.kind === "chat") return "A chat opens on this machine only.";
  if (!form.repo.trim()) return "Pick a repo, or type a folder's full path.";
  return undefined;
}

/** Why a login can't start a CLI, or undefined when it can (NewCliViewModel.From's Why). */
export function loginProblem(login: LoginCard): string | undefined {
  if (!login.signedIn) return `${login.displayName} isn't signed in on this machine.`;
  if (login.locked) return `${login.displayName} is locked.`;
  return undefined;
}

/** The logins to offer: the people first in the slice's order, the API key last. */
export const loginChoices = (logins: readonly LoginCard[]): LoginCard[] => [
  ...logins.filter((l) => !isApiKey(l.email)),
  ...logins.filter((l) => isApiKey(l.email)),
];

/** The login the dialog starts on: `preferred` when it can start one and isn't the API key, else the first person who can. Never the API key: billing is a person's choice. */
export function defaultLogin(logins: readonly LoginCard[], preferred?: string): string {
  const usable = logins.filter((l) => !isApiKey(l.email) && loginProblem(l) === undefined);
  const wanted = preferred ? usable.find((l) => l.email.toLowerCase() === preferred.toLowerCase()) : undefined;
  return (wanted ?? usable[0])?.email ?? "";
}

/** The models to offer for `provider`: its current one first, then the known ones. */
export const modelsFor = (providers: readonly CliProvider[], provider: string): readonly string[] =>
  providers.find((p) => p.key.toLowerCase() === provider.toLowerCase())?.models ?? [];

/** What the person has picked so far; anything not picked yet resolves to its default (resolveForm). */
export interface NewCliPicks {
  readonly login?: string;
  readonly provider?: string;
  readonly model?: string;
  readonly repo: string;
  readonly kind: CliPageKind;
  readonly elevated: boolean;
  readonly machine?: string;
  readonly shell?: HostShell;
}

/**
 * The form for `picks`: the default login, Claude (else the first provider), the provider's first model, and terminal for
 * one that can't open as a chat. A shell opens as a terminal, unelevated, on this machine.
 */
export function resolveForm(
  picks: NewCliPicks,
  logins: readonly LoginCard[],
  providers: readonly CliProvider[],
): NewCliForm {
  const provider = picks.provider ?? (providers.some((p) => p.key === claude) ? claude : (providers[0]?.key ?? claude));
  return {
    login: picks.login ?? defaultLogin(logins),
    provider,
    model: picks.model ?? modelsFor(providers, provider)[0] ?? "",
    repo: picks.repo,
    kind: supportsChat(provider) && !picks.shell ? picks.kind : "terminal",
    elevated: picks.elevated && !picks.shell,
    ...(picks.shell ? { shell: picks.shell } : picks.machine ? { machine: picks.machine } : {}),
  };
}

/** Why Start can't run with these picks, else undefined: a shell needs only a repo. */
export function formProblem(form: NewCliForm, logins: readonly LoginCard[]): string | undefined {
  if (form.shell) return form.repo.trim() ? undefined : "Pick a repo, or type a folder's full path.";
  if (logins.length === 0) return "No login is signed in on this machine.";
  const login = logins.find((l) => l.email === form.login);
  if (!login) return "Pick a login.";
  const why = loginProblem(login);
  if (why) return why;
  if (!form.provider) return "Pick a provider.";
  if (form.kind === "chat" && !supportsChat(form.provider)) return "Only Claude opens as a chat.";
  if (!form.repo.trim()) return "Pick a repo, or type a folder's full path.";
  return undefined;
}

/** cmd.cli.new's params for the form: only what differs from the defaults is sent; a shell sends its command and name. */
export function newCliParams(form: NewCliForm): NewCliParams {
  if (form.shell)
    return { login: form.login, repo: form.repo.trim(), commandLine: form.shell.command, title: form.shell.name };
  const params: { -readonly [K in keyof NewCliParams]: NewCliParams[K] } = {
    login: form.login,
    repo: form.repo.trim(),
    provider: form.provider,
  };
  if (form.model) params.model = form.model;
  if (form.kind !== "terminal") params.kind = form.kind;
  if (form.elevated) params.elevated = true;
  if (form.machine) params.machine = form.machine;
  return params;
}

/** How long a chat New CLI waits for its chat to show in the chats slice before saying it didn't (M.ORCH-T4699). */
export const newChatWaitMs = 15_000;

/** The login a chat opened for `login` is listed under: ChatHost's "" for the API key, else the email (M.ORCH-T4059). */
const chatLoginOf = (login: string): string => (isApiKey(login) ? "" : login.toLowerCase());

/** The chats open on `login`, in the chats slice's order. */
export const chatsOn = (chats: readonly ChatRow[], login: string): ChatRow[] =>
  chats.filter((c) => c.login.toLowerCase() === chatLoginOf(login));

/** The ids of the chats open on `login` now: taken before Start, so the one Start opens is the id not among them. */
export const chatIdsOn = (chats: readonly ChatRow[], login: string): ReadonlySet<string> =>
  new Set(chatsOn(chats, login).map((c) => c.chatId));

/** The chat Start opened on `login`: the first on that login whose id wasn't in `before`, else undefined while none is listed yet. */
export const newChatOn = (chats: readonly ChatRow[], login: string, before: ReadonlySet<string>): ChatRow | undefined =>
  chats.find((c) => c.login.toLowerCase() === chatLoginOf(login) && !before.has(c.chatId));
