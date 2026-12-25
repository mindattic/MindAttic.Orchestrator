import { Button } from "@mindattic/electron-react";
import { host } from "../host";
import "./people.css";

/**
 * The sign-in open on this PC (M.ORCH-T5057), from the users slice: what to do in the browser, and Show its window for a page that
 * gives a code to paste there; or why the last one didn't sign in. Nothing once one worked.
 */
export function SignInStep() {
  const step = host.useHostState("users")?.signIn;
  const focus = host.useHostCall("cmd.cli.focus");
  if (!step) return null;
  const { cliId } = step;
  return (
    <div className="orch-people__row" role={step.waiting ? "status" : "alert"} data-testid="sign-in-step">
      <span className={step.waiting ? "orch-people__step" : "orch-people__step orch-people__error"}>{step.text}</span>
      {cliId ? (
        <Button disabled={focus.loading} onClick={() => void focus.call({ tabId: cliId })}>
          Show its window
        </Button>
      ) : null}
    </div>
  );
}
