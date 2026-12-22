import { toast } from "@mindattic/electron-react";
import { host } from "../host";

/**
 * M.ORCH-T5535: one banner per login signed in as another account, at the top of the sidebar until it's put right. The shared
 * toast says the same, but toasts are drawn from the status bar and the docked sidebar has none.
 */
export function WrongAccountBanner() {
  const rows = host.useHostState("inbox")?.rows.filter((row) => row.rawKind === "wrong-account") ?? [];
  const copy = async (command: string) => {
    try {
      await navigator.clipboard.writeText(command);
      toast({ kind: "success", message: "Copied. Paste it into a PowerShell window." });
    } catch {
      toast({ kind: "warning", message: `Couldn't copy it. Run: ${command}` });
    }
  };
  return (
    <>
      {rows.map((row) => (
        <div key={row.key} className="orch-hotkey-banner orch-hotkey-banner--bad" role="alert">
          <p className="orch-hotkey-banner__text">
            <strong>Wrong account signed in</strong>
            <br />
            {row.title}
          </p>
          <div className="orch-hotkey-banner__actions">
            <button type="button" title={row.action} onClick={() => void copy(row.action)}>
              Copy sign-in command
            </button>
          </div>
        </div>
      ))}
    </>
  );
}
