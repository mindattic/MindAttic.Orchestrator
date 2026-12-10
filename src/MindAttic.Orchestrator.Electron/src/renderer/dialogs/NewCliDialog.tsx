import { Button, Checkbox, Combo, FormRow, Modal, Radio, RadioGroup, Select, toast } from "@mindattic/electron-react";
import { useCallback, useEffect, useState, useSyncExternalStore } from "react";
import { openRoute } from "../app/routes";
import "./dialogs.css";
import { host } from "../host";
import { listedShells } from "../hostInfo";
import {
  chatIdsOn,
  defaultPeerLogin,
  formProblem,
  isApiKey,
  loginChoices,
  loginProblem,
  modelsFor,
  newChatOn,
  newChatWaitMs,
  newCliParams,
  peerFormProblem,
  peerLoginProblem,
  peerMachines,
  resolveForm,
  supportsChat,
  type CliPageKind,
  type NewCliPicks,
} from "./newCli";

let open = false;
const listeners = new Set<() => void>();
const setOpen = (value: boolean) => {
  open = value;
  for (const listener of listeners) listener();
};

/** Shows the New CLI dialog (Dashboard > New CLI…). */
export const openNewCliDialog = (): void => {
  setOpen(true);
};

const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => listeners.delete(listener);
};

let chatsStarted = 0;

/** A chat Start opened, waited for: which Start it was, its login and the chats open on that login before Start. */
interface PendingChat {
  readonly start: number;
  readonly login: string;
  readonly before: ReadonlySet<string>;
}

/**
 * Mounts the New CLI dialog while it's open; rendered once inside the shell (a status item, so it has the host's context). It
 * outlives the dialog, so it also waits for a chat Start opened and shows its page once listed (M.ORCH-T4699).
 */
export function NewCliDialogHost() {
  const isOpen = useSyncExternalStore(subscribe, () => open);
  const [pending, setPending] = useState<PendingChat>();
  const done = useCallback(() => { setPending(undefined); }, []);
  return (
    <>
      {isOpen && <NewCliDialog onClose={() => { setOpen(false); }} onChatStarted={setPending} />}
      {pending && <NewChatOpener key={pending.start} pending={pending} onDone={done} />}
    </>
  );
}

/** Opens the chat `pending` waits for once the chats slice lists it, or says it didn't show within newChatWaitMs. */
function NewChatOpener({ pending, onDone }: { readonly pending: PendingChat; readonly onDone: () => void }) {
  const chats = host.useHostState("chats")?.chats;
  const chat = chats ? newChatOn(chats, pending.login, pending.before) : undefined;

  useEffect(() => {
    if (!chat) return;
    openRoute({ kind: "cli", tabId: chat.chatId });
    onDone();
  }, [chat, onDone]);

  useEffect(() => {
    const timer = setTimeout(() => {
      toast({ kind: "warning", message: "The chat was started but didn't show up; ChatHost may still be opening it." });
      onDone();
    }, newChatWaitMs);
    return () => { clearTimeout(timer); };
  }, [onDone]);

  return null;
}

const noPicks: NewCliPicks = { repo: "", kind: "terminal", elevated: false };

/**
 * WPF's NewCliWindow on the kit: a login (never the API key unless picked), a provider and its model from the Launcher's
 * list, a repo or a folder's full path, chat or terminal for Claude, and elevation; Start runs cmd.cli.new, which starts
 * the CLI headless, and its tab docks once its host registers. Another online mesh machine can be picked: its gateway starts
 * the CLI there, on a login signed in there, and it shows in that machine's sidebar section (M.ORCH-T4038). Off Windows a
 * TermHost shell can be picked in place of a provider, on this machine only (M.ORCH-T4663).
 */
export function NewCliDialog({
  onClose,
  onChatStarted,
}: {
  readonly onClose: () => void;
  readonly onChatStarted?: (pending: PendingChat) => void;
}) {
  const logins = loginChoices(host.useHostState("logins")?.logins ?? []);
  const repos = host.useHostState("repos")?.repos ?? [];
  const chats = host.useHostState("chats")?.chats ?? [];
  const peers = peerMachines(host.useHostState("sidebar")?.machines ?? []);
  const shells = listedShells(host.useHostState("host.info"));
  const providersCall = host.useHostCall("cmd.cli.providers");
  const start = host.useHostCall("cmd.cli.new");
  const providers = providersCall.data ?? [];
  const [picks, setPicks] = useState<NewCliPicks>(noPicks);
  const form = resolveForm(picks, logins, providers);

  useEffect(() => {
    void providersCall.call({});
    // Once per opening: the Launcher's providers don't change while the dialog is up.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const peer = form.machine ? peers.find((m) => m.nodeId === form.machine) : undefined;
  const problem = form.machine
    ? peer
      ? peerFormProblem(form, peer)
      : "That machine isn't online."
    : formProblem(form, logins);
  const loginOptions = peer
    ? peer.logins.map((l) => ({
        value: l.email,
        label: l.name === l.email ? l.email : `${l.name} (${l.email})`,
        disabled: peerLoginProblem(l, peer) !== undefined,
        description: peerLoginProblem(l, peer),
      }))
    : logins.map((l) => ({
        value: l.email,
        label: l.displayName === l.email ? l.email : `${l.displayName} (${l.email})`,
        disabled: loginProblem(l) !== undefined,
        description: loginProblem(l),
      }));
  const submit = async () => {
    if (problem || start.loading) return;
    const chat = form.kind === "chat" && !peer;
    const before = chatIdsOn(chats, form.login);
    const started = await start.call(newCliParams(form));
    if (started && chat) {
      onChatStarted?.({ start: ++chatsStarted, login: form.login, before });
      onClose();
    } else if (started) {
      toast({
        kind: "success",
        message: peer
          ? `Starting ${form.repo.trim()} on ${peer.name}; it shows under ${peer.name} once it's up.`
          : `Starting ${form.shell?.name ?? form.provider} in ${form.repo.trim()}; its tab opens once it's up.`,
      });
      onClose();
    } else if (started === false) {
      toast({ kind: "warning", message: `${form.repo.trim()} didn't start; the log says why.` });
    }
  };

  const models = modelsFor(providers, form.provider);
  return (
    <Modal
      open
      title="New CLI"
      size="md"
      onClose={onClose}
      footer={
        <>
          <span className="orch-newcli__problem" role="status" data-testid="new-cli-problem">
            {start.error?.message ?? problem ?? ""}
          </span>
          <Button onClick={onClose}>Cancel</Button>
          <Button variant="primary" disabled={problem !== undefined || start.loading} onClick={() => void submit()}>
            Start
          </Button>
        </>
      }
    >
      <form className="orch-newcli" data-testid="new-cli-dialog" onSubmit={(e) => { e.preventDefault(); void submit(); }}>
        {peers.length > 0 && (
          <FormRow label="Machine" hint={peer ? "Its gateway starts the CLI there." : undefined}>
            <Select
              options={[{ value: "", label: "This machine" }, ...peers.map((m) => ({ value: m.nodeId, label: m.name }))]}
              value={form.machine ?? ""}
              onValueChange={(nodeId) => {
                const machine = peers.find((m) => m.nodeId === nodeId);
                setPicks((p) => ({
                  ...p,
                  machine: machine?.nodeId,
                  shell: machine ? undefined : p.shell,
                  login: machine ? defaultPeerLogin(machine, p.login) : undefined,
                  kind: machine ? "terminal" : p.kind,
                  elevated: machine ? false : p.elevated,
                }));
              }}
            />
          </FormRow>
        )}
        <FormRow label="Login" hint={isApiKey(form.login) ? "Bills the API key's credits." : undefined}>
          <Select
            options={loginOptions}
            value={form.login || null}
            placeholder="No login signed in"
            onValueChange={(login) => { setPicks((p) => ({ ...p, login })); }}
          />
        </FormRow>
        {shells.length > 0 && !peer && (
          <FormRow label="Shell" hint={form.shell ? "Runs in the folder in place of a provider's CLI." : undefined}>
            <Select
              options={[{ value: "", label: "None: a provider's CLI" }, ...shells.map((s) => ({ value: s.name, label: s.name, description: s.command }))]}
              value={form.shell?.name ?? ""}
              onValueChange={(name) => { setPicks((p) => ({ ...p, shell: shells.find((s) => s.name === name) })); }}
            />
          </FormRow>
        )}
        <FormRow label="Provider">
          <Select
            options={providers.map((p) => ({ value: p.key, label: p.name }))}
            value={form.provider}
            disabled={form.shell !== undefined}
            onValueChange={(provider) => { setPicks((p) => ({ ...p, provider, model: undefined })); }}
          />
        </FormRow>
        <FormRow label="Model">
          <Select
            options={[{ value: "", label: "The provider's default" }, ...models.map((m) => ({ value: m, label: m }))]}
            value={form.model}
            disabled={form.shell !== undefined}
            onValueChange={(model) => { setPicks((p) => ({ ...p, model })); }}
          />
        </FormRow>
        <FormRow label="Repo or folder" hint="A repo from the list, or a folder's full path.">
          <Combo
            options={repos.map((r) => ({ value: r.name, label: r.name, description: r.path }))}
            value={form.repo}
            filter
            placeholder="Repo name or C:\path\to\folder"
            onValueChange={(repo) => { setPicks((p) => ({ ...p, repo })); }}
            onSelectOption={(option) => { setPicks((p) => ({ ...p, repo: option.value })); }}
          />
        </FormRow>
        <FormRow label="Page">
          <RadioGroup
            orientation="horizontal"
            value={form.kind}
            onValueChange={(kind) => { setPicks((p) => ({ ...p, kind: kind as CliPageKind })); }}
          >
            <Radio value="terminal">Terminal</Radio>
            <Radio value="chat" disabled={!supportsChat(form.provider) || peer !== undefined || form.shell !== undefined}>
              Chat
            </Radio>
          </RadioGroup>
        </FormRow>
        <FormRow label="Elevation">
          <Checkbox checked={form.elevated} disabled={peer !== undefined || form.shell !== undefined} onCheckedChange={(elevated) => { setPicks((p) => ({ ...p, elevated })); }}>
            Run as administrator
          </Checkbox>
        </FormRow>
      </form>
    </Modal>
  );
}
