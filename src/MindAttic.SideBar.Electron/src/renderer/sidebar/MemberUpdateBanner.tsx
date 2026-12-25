import { toast } from "@mindattic/electron-react";
import { host } from "../host";

/**
 * M.ORCH-T5007: on a member's own machine, one prompt per app the owner has a new version of. It names the version, its commit and
 * the machine that signed it, and sends back exactly those, so a version that came out since is refused and shown to answer afresh.
 * Nothing installs until Update now; Not now keeps the version here.
 */
export function MemberUpdateBanner() {
  const updates = host.useHostState("memberUpdates")?.updates ?? [];
  const accept = host.useHostCall("cmd.update.accept");
  const decline = host.useHostCall("cmd.update.decline");
  const answer = async (call: typeof accept.call, update: (typeof updates)[number], done: string) => {
    const { app, version, commit, name } = update;
    try {
      const why = await call({ app, version, commit });
      toast({ kind: why ? "warning" : "info", title: `${name} ${version}`, message: why ?? done });
    } catch (error) {
      toast({ kind: "warning", title: `${name} ${version}`, message: error instanceof Error ? error.message : String(error) });
    }
  };
  return (
    <>
      {updates.map((update) => (
        <div
          key={`${update.app} ${update.commit}`}
          className={`orch-hotkey-banner${update.problem ? " orch-hotkey-banner--bad" : ""}`}
          role="alert"
        >
          <p className="orch-hotkey-banner__text">
            <strong>
              {update.installing ? "Installing" : "Update to"} {update.name} {update.version}
              {update.installing ? "…" : "?"}
            </strong>
            <br />
            <span title={update.commit}>
              Commit {update.commit.slice(0, 8)}, signed on {update.from}.
              {update.installed ? ` You have ${update.installed}.` : ""}
            </span>
            {update.problem && !update.installing ? (
              <>
                <br />
                {update.problem}
              </>
            ) : null}
          </p>
          {update.installing ? null : (
            <div className="orch-hotkey-banner__actions">
              <button
                type="button"
                title="Installs this version and restarts SideBar. Running CLIs keep running."
                onClick={() => void answer(accept.call, update, "Installing it. SideBar restarts when it's in.")}
              >
                {update.problem ? "Try again" : "Update now"}
              </button>
              <button
                type="button"
                title="Keeps the version you have. If the mesh moves on without it, this computer can watch but takes no work until you update."
                onClick={() => void answer(decline.call, update, "Keeping the version you have. You'll be asked about the next one.")}
              >
                Not now
              </button>
            </div>
          )}
        </div>
      ))}
    </>
  );
}
