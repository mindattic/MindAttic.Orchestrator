import { Badge, Button, EmptyState, Toggle, toast } from "@mindattic/electron-react";
import type { SettingsContribution } from "@mindattic/electron-shell";
import { useState } from "react";
import { host } from "../host";
import { UserSettingsModal } from "../people/UserSettingsModal";
import "../people/people.css";
import {
  allocateAction,
  allocateText,
  allowAction,
  allowanceText,
  lockAction,
  masterAction,
  usageText,
  weeklyPaceText,
  type UnattendedCli,
  type UnattendedLogin,
} from "./pacing";

function CliRow({ cli }: { readonly cli: UnattendedCli }) {
  const set = host.useHostCall("cmd.allocate.set");
  const action = allocateAction(cli);
  return (
    <div className="orch-people__row" data-testid="pacing-cli">
      <div className="orch-people__who">
        <span className="orch-people__name">{cli.repo}</span>
        <span className="orch-people__facts">
          PID {cli.pid}
          {cli.node ? ` on ${cli.node}` : ""} · {allocateText(cli)}
          {cli.idle ? " · idle" : ""}
        </span>
      </div>
      <Button
        disabled={set.loading}
        onClick={() =>
          void set.call(action.params).then((changed) => {
            if (changed === 0)
              toast({
                kind: "warning",
                title: "/allocate not changed",
                message: !cli.node
                  ? `${cli.repo}'s CLI wasn't changed: its repo isn't known, or it has closed.`
                  : `${cli.repo}'s CLI wasn't changed: ${cli.node} didn't answer, its repo isn't known, or it has closed.`,
              });
          })
        }
        aria-label={`Turn /allocate on or off for ${cli.repo}`}
      >
        {action.label}
      </Button>
    </div>
  );
}

function LoginRow({ login, onCutoffs }: { readonly login: UnattendedLogin; readonly onCutoffs: () => void }) {
  const lock = host.useHostCall("cmd.users.lock");
  const allow = host.useHostCall("cmd.orgs.allow");
  const disallow = host.useHostCall("cmd.orgs.disallow");
  const action = lockAction(login);
  const allowance = allowAction(login);
  return (
    <section className="orch-people__section" aria-label={login.name} data-testid="pacing-login">
      <div className="orch-people__row">
        <div className="orch-people__who">
          <span className="orch-people__name">{login.name}</span>
          <span className="orch-people__facts">{login.line}</span>
          <span className="orch-people__facts">
            {login.weeklyPace.noFiveHourWindow
              ? "No 5-hour window"
              : login.weeklyPace.noFiveHourReading
                ? "No 5-hour reading"
                : `5-hour ${usageText(login.fiveHourUsed, login.fiveHourCutoffPercent)}`}{" "}
            · weekly {usageText(login.weeklyUsed, login.weeklyCutoffPercent)} · {allowanceText(login)}
          </span>
          <span className="orch-people__facts" data-testid="pacing-weekly-pace">
            Week: {weeklyPaceText(login.weeklyPace)}
          </span>
        </div>
        <Button onClick={onCutoffs} aria-label={`Cutoffs for ${login.email}`}>
          Cutoffs…
        </Button>
        <Button
          disabled={allow.loading || disallow.loading}
          onClick={() => {
            if (!allowance.allow) void disallow.call({ email: login.email });
            else
              void allow.call({ email: login.email }).then((allowed) => {
                if (allowed === false)
                  toast({
                    kind: "warning",
                    title: "Not allowed",
                    message: `${login.name}'s weekly reset isn't known here, so there is no time to allow it until.`,
                  });
              });
          }}
          aria-label={`${allowance.allow ? "Allow" : "Disallow"} ${login.email} past its weekly target`}
        >
          {allowance.label}
        </Button>
        <Button
          disabled={lock.loading}
          onClick={() => void lock.call({ email: login.email, locked: action.locked })}
          aria-label={`${action.label} ${login.email}`}
        >
          {action.label}
        </Button>
      </div>
      {login.clis.map((cli) => (
        <CliRow key={cli.sessionId} cli={cli} />
      ))}
    </section>
  );
}

/**
 * Pacing and allocation (M.ORCH-T3773), over Core's unattended slice: pacing on or off (one switch, cmd.settings.set Pacing), the
 * master /allocate switch (cmd.unattended.pauseAll and resumeAll), and per login its cutoffs (User Settings, cmd.orgs.limit),
 * lock (cmd.users.lock), its allowance past the weekly target (cmd.orgs.allow and disallow) and each CLI's /allocate (cmd.allocate.set; the other mesh machines' CLIs are listed too, each naming its machine, M.ORCH-T4306). Nothing here changes on its own:
 * each control sends only what the person sets, and the API key is never listed or chosen.
 */
export function PacingPanel() {
  const unattended = host.useHostState("unattended");
  const pause = host.useHostCall("cmd.unattended.pauseAll");
  const resume = host.useHostCall("cmd.unattended.resumeAll");
  const setSetting = host.useHostCall("cmd.settings.set");
  const [editing, setEditing] = useState<string | undefined>(undefined);
  const [pacingSet, setPacingSet] = useState<{ readonly on: boolean; readonly was: boolean } | undefined>(undefined);
  if (!unattended)
    return <EmptyState title="Pacing and allocation" description="Waiting for UiHost's unattended state." />;
  const master = masterAction(unattended.allocateOn);
  const busy = pause.loading || resume.loading;
  return (
    <div className="orch-people" data-testid="pacing-panel">
      <div className="orch-people__row">
        <div className="orch-people__who">
          <span className="orch-people__name">/allocate</span>
          <span className="orch-people__facts">
            <Badge kind={unattended.allocateOn ? "success" : "warn"}>{unattended.allocateOn ? "on" : "paused"}</Badge>
          </span>
        </div>
        <Button
          disabled={busy}
          onClick={() => void (master.pause ? pause.call({}) : resume.call({}))}
          aria-label={`${master.label}: the master /allocate switch`}
        >
          {master.label}
        </Button>
      </div>
      <div className="orch-people__row">
        <div className="orch-people__who">
          <span className="orch-people__name">Pace to the reset</span>
          <span className="orch-people__facts">
            <Badge kind={unattended.pacing ? "success" : "warn"}>{unattended.pacing ? "on" : "off"}</Badge>
          </span>
        </div>
        <Toggle
          checked={pacingSet?.was === unattended.pacing ? pacingSet.on : unattended.pacing}
          disabled={setSetting.loading}
          onCheckedChange={(on) => {
            setPacingSet({ on, was: unattended.pacing });
            void setSetting.call({ setting: "Pacing", value: String(on) }).then((saved) => {
              if (saved !== true) setPacingSet(undefined);
            });
          }}
          aria-label="Pacing"
          data-testid="pacing-switch"
        />
      </div>
      {unattended.logins.map((login) => (
        <LoginRow
          key={login.email}
          login={login}
          onCutoffs={() => {
            setEditing(login.email);
          }}
        />
      ))}
      {unattended.unplaced.map((cli) => (
        <CliRow key={cli.sessionId} cli={cli} />
      ))}
      <UserSettingsModal
        email={editing}
        onClose={() => {
          setEditing(undefined);
        }}
      />
    </div>
  );
}

/** Settings > Pacing and allocation (M.ORCH-T3773): the same section as panel/pacing. */
export const pacingSettings: SettingsContribution = {
  id: "orchestrator.pacing",
  title: "Pacing and allocation",
  description:
    "Each login's cutoffs, lock and allowance, pacing and /allocate. Only what you set here is sent; nothing changes on its own, and the API key is never chosen.",
  component: PacingPanel,
};
