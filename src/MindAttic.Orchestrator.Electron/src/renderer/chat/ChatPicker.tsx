import { Button, Combo, FormRow, Select, TextArea } from "@mindattic/electron-react";
import { useState } from "react";
import { host } from "../host";
import { defaultLogin, loginChoices, loginProblem } from "../dialogs/newCli";
import { ChatPage } from "./ChatPage";
import { chatClient, type SentMessage } from "./useTranscript";
import "./chat.css";

interface Started {
  readonly chatId: string;
  readonly title: string;
  readonly sent: SentMessage;
}

/** /chat (temporary, M.ORCH-T4691): a login, a folder and a first message start a ChatHost chat shown below. */
export function ChatPicker() {
  const logins = loginChoices(host.useHostState("logins")?.logins ?? []);
  const repos = host.useHostState("repos")?.repos ?? [];
  const [pickedLogin, setLogin] = useState<string>();
  const [cwd, setCwd] = useState("");
  const [text, setText] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [started, setStarted] = useState<Started | null>(null);
  const login = pickedLogin ?? defaultLogin(logins);

  if (started) return <ChatPage key={started.chatId} chatId={started.chatId} title={started.title} sent={started.sent} />;

  const problem = !login
    ? "Pick a login."
    : !cwd.trim()
      ? "Pick a repo, or type a folder's full path."
      : !text.trim()
        ? "Type a first message."
        : undefined;
  const start = async () => {
    if (problem || busy) return;
    setBusy(true);
    setError(null);
    try {
      const client = chatClient();
      const folder = cwd.trim();
      const { chatId } = await client.create({ login, cwd: folder });
      const { messageId } = await client.send({ chatId, text });
      setStarted({ chatId, title: folder, sent: { messageId, text } });
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <form className="orch-chat-picker" data-testid="chat-picker" onSubmit={(e) => { e.preventDefault(); void start(); }}>
      <FormRow label="Login">
        <Select
          options={logins.map((l) => ({
            value: l.email,
            label: l.displayName === l.email ? l.email : `${l.displayName} (${l.email})`,
            disabled: loginProblem(l) !== undefined,
            description: loginProblem(l),
          }))}
          value={login || null}
          placeholder="No login signed in"
          onValueChange={setLogin}
        />
      </FormRow>
      <FormRow label="Folder" hint="A repo from the list, or a folder's full path.">
        <Combo
          options={repos.map((r) => ({ value: r.path, label: r.name, description: r.path }))}
          value={cwd}
          filter
          placeholder="C:\path\to\folder"
          onValueChange={setCwd}
          onSelectOption={(option) => { setCwd(option.value); }}
        />
      </FormRow>
      <FormRow label="Message">
        <TextArea value={text} onValueChange={setText} rows={4} autoGrow maxRows={12} />
      </FormRow>
      <div className="orch-chat-picker__actions">
        <span className="orch-chat__meta" role="status">{error ?? problem ?? ""}</span>
        <Button variant="primary" type="submit" disabled={problem !== undefined || busy}>
          Start chat
        </Button>
      </div>
    </form>
  );
}
