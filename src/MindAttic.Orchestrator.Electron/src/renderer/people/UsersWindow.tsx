import { Button, Modal } from "@mindattic/electron-react";
import { navigateTo } from "@mindattic/electron-shell";
import { useState } from "react";
import { host } from "../host";
import { loginCount, NO_COMMAND_TIP, userFacts } from "./people";
import { UserSettingsModal } from "./UserSettingsModal";
import "./people.css";

/**
 * Settings > Users (WPF's UsersWindow): every login from the users slice (never the API key) with its name, email, whether
 * it is signed in and locked and its running CLIs. Settings… opens User Settings; Sign in opens the login's browser sign-in
 * and Sign out signs it out, both run by Core (M.ORCH-T4036); Lock and Delete have no command yet (M.ORCH-T4037).
 */
export function UsersWindow() {
  const users = host.useHostState("users")?.users ?? [];
  const [editing, setEditing] = useState<string | undefined>(undefined);
  const signIn = host.useHostCall("cmd.users.signIn");
  const signOut = host.useHostCall("cmd.users.signOut");
  const close = () => {
    navigateTo("/");
  };
  return (
    <>
      <Modal open onClose={close} title="Users" size="lg" footer={<Button onClick={close}>Close</Button>}>
        <div className="orch-people" data-testid="users-window">
          <p className="orch-people__muted">
            Every login on this PC. Lock stops a login opening a CLI or taking work until it&apos;s unlocked; Delete
            removes it for good.
          </p>
          <p>{loginCount(users)}</p>
          {users.map((user) => (
            <div key={user.email} className="orch-people__row">
              <div className="orch-people__who">
                <span className="orch-people__name">{user.title}</span>
                <span className="orch-people__facts">{userFacts(user)}</span>
              </div>
              <Button
                aria-label={`Settings for ${user.email}`}
                onClick={() => {
                  setEditing(user.email);
                }}
              >
                Settings…
              </Button>
              <Button
                disabled={signIn.loading || signOut.loading}
                onClick={() => void (user.signedIn ? signOut : signIn).call({ email: user.email })}
                aria-label={`${user.signedIn ? "Sign out" : "Sign in"} ${user.email}`}
              >
                {user.signedIn ? "Sign out" : "Sign in"}
              </Button>
              <Button disabled title={NO_COMMAND_TIP} aria-label={`${user.locked ? "Unlock" : "Lock"} ${user.email}`}>
                {user.locked ? "Unlock" : "Lock"}
              </Button>
              <Button disabled title={NO_COMMAND_TIP} aria-label={`Delete ${user.email}`}>
                Delete…
              </Button>
            </div>
          ))}
        </div>
      </Modal>
      <UserSettingsModal
        email={editing}
        onClose={() => {
          setEditing(undefined);
        }}
      />
    </>
  );
}
