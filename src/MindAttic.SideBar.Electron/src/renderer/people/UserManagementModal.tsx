import { Button, FormRow, Modal, Textbox } from "@mindattic/electron-react";
import { useState } from "react";
import { carryOut } from "../app/hostInstruction";
import { closePanel, openRoute } from "../app/routes";
import { host } from "../host";
import { credentialState, emailProblem, type UserCredentialRow } from "./people";
import { SignInStep } from "./SignInStep";
import "./people.css";

/**
 * Dashboard > User Management (WPF's LoginsModal): Add login for an email, Sign in all and Report, then each roster member's
 * credential state. Add login and Sign in all open each login's browser sign-in from Core (M.ORCH-T4036), one sign-in at a
 * time; Report writes the usage report and opens it. A credential is only ever said to be saved or not: Edit… takes a new
 * password and saves or deletes it (cmd.users.saveCredential, cmd.users.deleteCredential, M.ORCH-T4037), and no password ever
 * comes back to this window.
 */
export function UserManagementModal() {
  const credentials = host.useHostState("users")?.credentials ?? [];
  const [email, setEmail] = useState("");
  const problem = email.trim() === "" ? undefined : emailProblem(email.trim());
  const addLogin = host.useHostCall("cmd.users.addLogin");
  const signIn = host.useHostCall("cmd.users.signIn");
  const report = host.useHostCall("cmd.report.usage");
  const signingIn = addLogin.loading || signIn.loading;
  const close = () => {
    closePanel();
  };
  const footer = (
    <>
      <Button
        onClick={() => {
          openRoute({ kind: "panel", name: "people" });
        }}
      >
        Users…
      </Button>
      <Button variant="primary" onClick={close}>
        Close
      </Button>
    </>
  );
  return (
    <Modal open onClose={close} title="User Management" size="lg" footer={footer}>
      <div className="orch-people" data-testid="user-management">
        <div className="orch-people__section">ORGANIZATION LOGINS</div>
        <p className="orch-people__muted">
          Sign in a per-CLI login for an email, sign in every roster account that has none yet, or write the usage
          report.
        </p>
        <FormRow label="Email of the login to add" error={problem}>
          <Textbox type="email" value={email} onValueChange={setEmail} placeholder="name@company.com" />
        </FormRow>
        <div className="orch-people__row">
          <Button
            disabled={signingIn || email.trim() === "" || problem !== undefined}
            title="Opens the login's own sign-in in a private browser window"
            onClick={() => {
              void addLogin.call({ email: email.trim() }).then((ok) => {
                if (ok) setEmail("");
              });
            }}
          >
            Add login
          </Button>
          <Button
            disabled={signingIn}
            title="Signs every roster account in to its own login, one browser sign-in at a time"
            onClick={() => void signIn.call({})}
          >
            Sign in all
          </Button>
          <Button
            disabled={report.loading}
            title="Writes the usage report and opens it"
            onClick={() => void report.call({}).then(carryOut)}
          >
            Report
          </Button>
        </div>
        <SignInStep />
        <div className="orch-people__section">USER CREDENTIALS</div>
        <p className="orch-people__muted">
          Whether each roster member&apos;s email account password is kept in MindAttic Vault.
        </p>
        {credentials.map((row) => (
          <CredentialRow key={row.email} row={row} />
        ))}
      </div>
    </Modal>
  );
}

/** One member's credential: saved or not, and Edit… opens a password box (empty, never the saved one) with Save and Delete. */
function CredentialRow({ row }: { readonly row: UserCredentialRow }) {
  const [editing, setEditing] = useState(false);
  const [password, setPassword] = useState("");
  const save = host.useHostCall("cmd.users.saveCredential");
  const remove = host.useHostCall("cmd.users.deleteCredential");
  const done = (ok: boolean | undefined) => {
    if (!ok) return;
    setPassword("");
    setEditing(false);
  };
  return (
    <div className="orch-people__row">
      <div className="orch-people__who">
        <span className="orch-people__name">{row.name}</span>
        <span className="orch-people__facts">{row.email}</span>
      </div>
      <span className="orch-people__muted">{credentialState(row)}</span>
      {editing ? (
        <>
          <Textbox
            secret
            value={password}
            onValueChange={setPassword}
            placeholder="Password"
            aria-label={`Password for ${row.name}`}
          />
          <Button
            variant="primary"
            disabled={password === "" || save.loading}
            onClick={() => void save.call({ email: row.email, password }).then(done)}
          >
            Save
          </Button>
          <Button
            disabled={!row.hasCredential || remove.loading}
            onClick={() => void remove.call({ email: row.email }).then(done)}
          >
            Delete
          </Button>
          <Button
            onClick={() => {
              setPassword("");
              setEditing(false);
            }}
          >
            Cancel
          </Button>
        </>
      ) : (
        <Button
          aria-label={`Edit the credential for ${row.name}`}
          onClick={() => {
            setEditing(true);
          }}
        >
          Edit…
        </Button>
      )}
    </div>
  );
}
