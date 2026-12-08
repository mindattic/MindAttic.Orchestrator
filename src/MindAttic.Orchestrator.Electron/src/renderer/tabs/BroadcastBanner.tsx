import { Button, toast } from "@mindattic/electron-react";
import { useEffect } from "react";
import { host } from "../host";
import { broadcastPaused, pauseCall, watchersLine } from "./tabStrip";

/**
 * WPF's "Being watched" banner over the shown CLI: who else has it on screen (the presence slice), and Pause broadcast
 * (Ctrl+Shift+B, even while the terminal holds focus) and Pause all through cmd.broadcast.pause (M.ORCH-T4035). It shows
 * while someone watches or the CLI's broadcast is paused.
 */
export function BroadcastBanner({ tabId }: { readonly tabId: string }) {
  const presence = host.useHostState("presence");
  const broadcast = host.useHostState("broadcast");
  const pause = host.useHostCall("cmd.broadcast.pause");
  const line = watchersLine(presence?.viewers[tabId]);
  const paused = broadcastPaused(broadcast, tabId);
  const pauseAll = broadcast?.pauseAll ?? false;

  const send = async (params: Parameters<typeof pause.call>[0]) => {
    if ((await pause.call(params)) === undefined) toast({ kind: "error", message: "Couldn't change the broadcast." });
  };

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (!event.ctrlKey || !event.shiftKey || event.altKey || event.key.toLowerCase() !== "b") return;
      event.preventDefault();
      event.stopPropagation();
      void send(pauseCall(tabId, !paused));
    };
    window.addEventListener("keydown", onKeyDown, true);
    return () => {
      window.removeEventListener("keydown", onKeyDown, true);
    };
  });

  if (!line && !paused) return null;
  const text = [line, paused ? "Broadcast paused: remote viewers see nothing until you resume." : undefined]
    .filter(Boolean)
    .join(" ");
  return (
    <div className="orch-broadcast" role="status" aria-label="Remote viewers">
      <span className="orch-broadcast__text">{text}</span>
      <Button title="Pause or resume what remote viewers see of this CLI (Ctrl+Shift+B)" onClick={() => void send(pauseCall(tabId, !paused))}>
        {paused ? "Resume broadcast" : "Pause broadcast"}
      </Button>
      <Button onClick={() => void send({ all: true, paused: !pauseAll })}>{pauseAll ? "Resume all" : "Pause all"}</Button>
    </div>
  );
}
