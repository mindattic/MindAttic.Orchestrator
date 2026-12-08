import { Button, FormRow, Modal, Textbox } from "@mindattic/electron-react";
import { navigateTo } from "@mindattic/electron-shell";
import { useState } from "react";
import { openRoute } from "../app/routes";
import { host } from "../host";
import { credentialState, emailProblem, NO_COMMAND_TIP, WPF_ONLY_TIP } from "./people";
import "./people.css";

/**
 * Dashboard > User Management (WPF's LoginsModal): Add login for an email, Sign in all and Report, then each roster member's
 * credential state. The sign-in commands open a browser and run in WPF until M.ORCH-T4036, so their buttons are disabled
 * here (Add login still checks the email). A credential is only ever said to be saved or not: the password never reaches
 * this window, and editing it stays in WPF (M.ORCH-T4037).
 */
export function UserManagementModal() {
  const credentials = host.useHostState("users")?.credentials ?? [];
  const [email, setEmail] = useState("");
  const problem = email.trim() === "" ? undefined : emailProblem(email.trim());
  const close = () => {
    navigateTo("/");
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
          <Button disabled title={WPF_ONLY_TIP}>
            Add login
          </Button>
          <Button disabled title={WPF_ONLY_TIP}>
            Sign in all
          </Button>
          <Button disabled title="Writes the usage report; runs in the WPF dashboard for now (M.ORCH-T4036)">
            Report
          </Button>
        </div>
        <div className="orch-people__section">USER CREDENTIALS</div>
        <p className="orch-people__muted">
          Whether each roster member&apos;s email account password is kept in MindAttic Vault.
        </p>
        {credentials.map((row) => (
          <div key={row.email} className="orch-people__row">
            <div className="orch-people__who">
              <span className="orch-people__name">{row.name}</span>
              <span className="orch-people__facts">{row.email}</span>
            </div>
            <span className="orch-people__muted">{credentialState(row)}</span>
            <Button disabled title={NO_COMMAND_TIP} aria-label={`Edit the credential for ${row.name}`}>
              Edit…
            </Button>
          </div>
        ))}
      </div>
    </Modal>
  );
}
