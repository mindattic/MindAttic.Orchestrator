import { Button, Combo, EmptyState, FormRow, TextArea, toast } from "@mindattic/electron-react";
import { currentLocation, formatLocation, navigateTo, type PageProps } from "@mindattic/electron-shell";
import { useEffect, useRef, useState } from "react";
import { parseRoute } from "../../shared/deeplink";
import { host } from "../host";
import { chosenPath } from "../restore";
import "../chat/chat.css";

/** login/{email}: one login's page, which opens on the tab the login last had on screen while that one is open (M.ORCH-T4349). */
export function LoginPage({ params }: PageProps) {
  const email = params.email ?? "";
  const tabs = host.useHostState("tabs");
  const sessions = host.useHostState("sessions");
  const settled = useRef<string | undefined>(undefined);

  useEffect(() => {
    if (!tabs || !sessions || settled.current === email) return;
    settled.current = email;
    const route = parseRoute(formatLocation(currentLocation()));
    if (route?.kind !== "login" || route.email.toLowerCase() !== email.toLowerCase()) return;
    const to = chosenPath(sessions.chosen, email, tabs);
    if (to) navigateTo(to, { replace: true });
  }, [email, tabs, sessions]);

  const count = tabs?.logins.find((entry) => entry.login === email)?.tabs.length ?? 0;
  const card = host.useHostState("logins")?.logins.find((entry) => entry.email.toLowerCase() === email.toLowerCase());
  return (
    <>
      <EmptyState title={email} description={count === 1 ? "1 CLI" : `${count.toLocaleString()} CLIs`} />
      {count === 0 && card?.signedIn && !card.locked && <StartChat login={email} />}
    </>
  );
}

/**
 * A login's page with no CLI (M.ORCH-T4872): what WPF's respawned Launcher offered, a folder and a first message that start a
 * chat on this login through cmd.cli.new, which opens it as the login's next tab. Nothing opens until the person asks.
 */
function StartChat({ login }: { readonly login: string }) {
  const repos = host.useHostState("repos")?.repos ?? [];
  const start = host.useHostCall("cmd.cli.new");
  const [folder, setFolder] = useState("");
  const [text, setText] = useState("");
  const [busy, setBusy] = useState(false);
  const problem = !folder.trim() ? "Pick a repo, or type a folder's full path." : !text.trim() ? "Type a first message." : undefined;

  const submit = async () => {
    if (problem !== undefined || busy) return;
    setBusy(true);
    try {
      const done = await start.call({ login, repo: folder.trim(), prompt: text, kind: "chat" });
      if (done) {
        setText("");
        toast({ kind: "success", message: "Starting the chat: it opens as this login's tab." });
      } else toast({ kind: "error", message: "Couldn't start the chat." });
    } finally {
      setBusy(false);
    }
  };

  return (
    <form
      className="orch-chat-picker"
      data-testid="login-start-chat"
      onSubmit={(event) => {
        event.preventDefault();
        void submit();
      }}
    >
      <FormRow label="Folder" hint="A repo from the list, or a folder's full path.">
        <Combo
          options={repos.map((repo) => ({ value: repo.path, label: repo.name, description: repo.path }))}
          value={folder}
          filter
          placeholder="C:\path\to\folder"
          onValueChange={setFolder}
          onSelectOption={(option) => {
            setFolder(option.value);
          }}
        />
      </FormRow>
      <FormRow label="Message">
        <TextArea value={text} onValueChange={setText} rows={4} autoGrow maxRows={12} />
      </FormRow>
      <div className="orch-chat-picker__actions">
        <span className="orch-chat__meta" role="status">
          {problem ?? ""}
        </span>
        <Button variant="primary" type="submit" disabled={problem !== undefined || busy}>
          Start chat
        </Button>
      </div>
    </form>
  );
}
