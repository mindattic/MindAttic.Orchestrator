import { Button } from "@mindattic/electron-react";
import { host } from "../host";
import { watchersLine } from "./tabStrip";

/**
 * WPF's "Being watched" banner over the shown CLI: who else has it on screen (the presence slice). Pausing what viewers see has
 * no command yet, so its buttons show disabled.
 */
export function BroadcastBanner({ tabId }: { readonly tabId: string }) {
  const presence = host.useHostState("presence");
  const line = watchersLine(presence?.viewers[tabId]);
  if (!line) return null;
  return (
    <div className="orch-broadcast" role="status" aria-label="Remote viewers">
      <span className="orch-broadcast__text">{line}</span>
      <Button disabled title="Pausing the broadcast lands with its own command">
        Pause broadcast
      </Button>
      <Button disabled title="Pausing the broadcast lands with its own command">
        Pause all
      </Button>
    </div>
  );
}
