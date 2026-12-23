import { host } from "../../host";
import { idleNote } from "../foreman";
import { usePollClock } from "../waitClock";
import "../foreman.css";

/** Why this machine's CLI is idle, and for how long, after its name on its row (M.ORCH-T5556), as the Foreman last saw it. Past the
 * idle limit it takes a warning sign as well as the warning colour. */
export function ForemanNote({ tabId }: { readonly tabId: string }) {
  const cli = host.useHostState("foreman")?.clis.find((each) => each.session === tabId);
  const now = usePollClock();
  const note = cli && idleNote(cli, now);
  if (!note) return null;
  return (
    <span className={cli.overLimit ? "orch-foreman-note orch-foreman-note--over" : "orch-foreman-note"} title={note.tip}>
      {cli.overLimit && (
        <span role="img" aria-label="Past the idle limit">
          {"\u26A0\uFE0E "}
        </span>
      )}
      {note.text}
    </span>
  );
}
