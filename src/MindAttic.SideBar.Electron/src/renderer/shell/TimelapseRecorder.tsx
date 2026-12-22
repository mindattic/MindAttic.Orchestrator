import { useEffect, useRef } from "react";
import { host } from "../host";
import { hasCapability } from "../hostInfo";
import { orchestratorNative } from "../native";
import { everyPoll } from "../shared/poll";

/**
 * WPF's TimelapseCapture for Electron's own window (M.ORCH-T4068): at each poll it asks cmd.timelapse.due (which also
 * stitches each finished 5-hour window into its GIF) and, when a frame is due, has Main capture the window and hands the PNG to
 * cmd.timelapse.frame. Mounted once as a status item; renders nothing.
 */
export function TimelapseRecorder() {
  const due = host.useHostCall("cmd.timelapse.due");
  const frame = host.useHostCall("cmd.timelapse.frame");
  // Only where the backend's OS has it (M.ORCH-T4644): elsewhere there is nothing to call.
  const on = hasCapability(host.useHostState("host.info"), "timelapse");
  const latest = useRef({ due, frame });

  useEffect(() => {
    latest.current = { due, frame };
  }, [due, frame]);

  useEffect(() => {
    const capture = orchestratorNative()?.captureWindow;
    if (!on || !capture) return undefined;
    let busy = false;
    const tick = async () => {
      if (busy) return;
      busy = true;
      try {
        if ((await latest.current.due.call({})) !== true) return;
        const png = await capture();
        if (png) await latest.current.frame.call({ png });
      } catch {
        // A failed check or capture waits for the next tick, as WPF's does.
      } finally {
        busy = false;
      }
    };
    void tick();
    return everyPoll(tick);
  }, [on]);

  return null;
}
