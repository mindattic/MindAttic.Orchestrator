import { Button, Checkbox, Combo, FormRow, Modal, Radio, RadioGroup, Select, toast } from "@mindattic/electron-react";
import { useEffect, useState, useSyncExternalStore } from "react";
import "./dialogs.css";
import { host } from "../host";
import {
  formProblem,
  isApiKey,
  loginChoices,
  loginProblem,
  modelsFor,
  newCliParams,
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

/** Mounts the New CLI dialog while it's open; rendered once inside the shell (a status item, so it has the host's context). */
export function NewCliDialogHost() {
  const isOpen = useSyncExternalStore(subscribe, () => open);
  return isOpen ? <NewCliDialog onClose={() => { setOpen(false); }} /> : null;
}

const noPicks: NewCliPicks = { repo: "", kind: "terminal", elevated: false };

/**
 * WPF's NewCliWindow on the kit: a login (never the API key unless picked), a provider and its model from the Launcher's
 * list, a repo or a folder's full path, chat or terminal for Claude, and elevation; Start runs cmd.cli.new, which starts
 * the CLI headless, and its tab docks once its host registers.
 */
export function NewCliDialog({ onClose }: { readonly onClose: () => void }) {
  const logins = loginChoices(host.useHostState("logins")?.logins ?? []);
  const repos = host.useHostState("repos")?.repos ?? [];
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

  const problem = formProblem(form, logins);
  const submit = async () => {
    if (problem || start.loading) return;
    const started = await start.call(newCliParams(form));
    if (started) {
      toast({ kind: "success", message: `Starting ${form.provider} in ${form.repo.trim()}; its tab opens once it's up.` });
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
        <FormRow label="Login" hint={isApiKey(form.login) ? "Bills the API key's credits." : undefined}>
          <Select
            options={logins.map((l) => ({
              value: l.email,
              label: l.displayName === l.email ? l.email : `${l.displayName} (${l.email})`,
              disabled: loginProblem(l) !== undefined,
              description: loginProblem(l),
            }))}
            value={form.login || null}
            placeholder="No login signed in"
            onValueChange={(login) => { setPicks((p) => ({ ...p, login })); }}
          />
        </FormRow>
        <FormRow label="Provider">
          <Select
            options={providers.map((p) => ({ value: p.key, label: p.name }))}
            value={form.provider}
            onValueChange={(provider) => { setPicks((p) => ({ ...p, provider, model: undefined })); }}
          />
        </FormRow>
        <FormRow label="Model">
          <Select
            options={[{ value: "", label: "The provider's default" }, ...models.map((m) => ({ value: m, label: m }))]}
            value={form.model}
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
            <Radio value="chat" disabled={!supportsChat(form.provider)}>
              Chat
            </Radio>
          </RadioGroup>
        </FormRow>
        <FormRow label="Elevation">
          <Checkbox checked={form.elevated} onCheckedChange={(elevated) => { setPicks((p) => ({ ...p, elevated })); }}>
            Run as administrator
          </Checkbox>
        </FormRow>
      </form>
    </Modal>
  );
}
