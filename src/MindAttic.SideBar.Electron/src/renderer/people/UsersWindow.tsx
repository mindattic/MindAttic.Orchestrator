import { Button, confirm, Modal } from "@mindattic/electron-react";
import { useState } from "react";
import { closePanel } from "../app/routes";
import { openNewCliDialog } from "../dialogs/NewCliDialog";
import { host } from "../host";
import { deleteLoginTip, loginCount, loginWindowsOf, startClisProblem, userFacts, windowsFact } from "./people";
import { SignInStep } from "./SignInStep";
import { UserSettingsModal } from "./UserSettingsModal";
import "./people.css";

/**
 * Settings > Users (WPF's UsersWindow): every login from the users slice (never the API key) with its name, email, whether
 * it is signed in and locked and its running CLIs. Settings… opens User Settings; Sign in opens the login's browser sign-in
 * and Sign out signs it out, both run by Core (M.ORCH-T4036); Lock or Unlock and Delete (after a confirm, only with no CLI
 * running) run cmd.users.lock and cmd.users.delete (M.ORCH-T4037). Each row also says how many of its CLIs have their own window
 * open (the tabs slice), and Start CLIs… opens the New CLI dialog on that login, one terminal CLI per repo ticked; Sign in all
 * signs in every roster account with no login yet (M.ORCH-T4986). While a sign-in is open, or after one failed, SignInStep says what to
 * do (M.ORCH-T5057); a signed-in row names its plan.
 */
export function UsersWindow() {
  const users = host.useHostState("users")?.users ?? [];
  const tabs = host.useHostState("tabs");
  const [editing, setEditing] = useState<string | undefined>(undefined);
  const signIn = host.useHostCall("cmd.users.signIn");
  const signOut = host.useHostCall("cmd.users.signOut");
  const lock = host.useHostCall("cmd.users.lock");
  const remove = host.useHostCall("cmd.users.delete");
  const deleteLogin = async (email: string, title: string) => {
    const ok = await confirm({
      title: "Delete login?",
      message: `Delete ${title} (${email})? It leaves the member roster and its node leaves the tree. Its login folder isn't deleted: it moves to a dated backup under .claude-accounts\\.deleted, so it can be restored.`,
      confirmLabel: "Delete",
    });
    if (ok) await remove.call({ email });
  };
  const close = () => {
    closePanel();
  };
  const startClis = (email: string) => {
    closePanel();
    openNewCliDialog(email);
  };
  const footer = (
    <>
      <Button
        disabled={signIn.loading || signOut.loading}
        title="Signs every roster account in to its own login, one browser sign-in at a time"
        onClick={() => void signIn.call({})}
      >
        Sign in all
      </Button>
      <Button onClick={close}>Close</Button>
    </>
  );
  return (
    <>
      <Modal open onClose={close} title="Users" size="lg" footer={footer}>
        <div className="orch-people" data-testid="users-window">
          <p className="orch-people__muted">
            Every login on this PC. Lock stops a login opening a CLI or taking work until it&apos;s unlocked; Delete
            removes it for good.
          </p>
          <SignInStep />
          <p>{loginCount(users)}</p>
          {users.map((user) => (
            <div key={user.email} className="orch-people__row">
              <div className="orch-people__who">
                <span className="orch-people__name">{user.title}</span>
                <span className="orch-people__facts">{userFacts(user)}</span>
                <span className="orch-people__facts" data-testid="user-windows">
                  {windowsFact(loginWindowsOf(tabs, user.email))}
                </span>
              </div>
              <Button
                disabled={startClisProblem(user) !== undefined}
                title={startClisProblem(user) ?? "Pick repos and start one terminal CLI on each, on this login"}
                onClick={() => {
                  startClis(user.email);
                }}
                aria-label={`Start CLIs on ${user.email}`}
              >
                Start CLIs…
              </Button>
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
              <Button
                disabled={lock.loading}
                onClick={() => void lock.call({ email: user.email, locked: !user.locked })}
                aria-label={`${user.locked ? "Unlock" : "Lock"} ${user.email}`}
              >
                {user.locked ? "Unlock" : "Lock"}
              </Button>
              <Button
                disabled={remove.loading || user.runningClis.length > 0}
                title={deleteLoginTip(user)}
                onClick={() => void deleteLogin(user.email, user.title)}
                aria-label={`Delete ${user.email}`}
              >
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
