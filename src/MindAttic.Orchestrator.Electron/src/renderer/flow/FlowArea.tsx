import { EmptyState } from "@mindattic/electron-react";
import { useEffect, useMemo, useRef, useState } from "react";
import { host } from "../host";
import { CliTable } from "./CliTable";
import { FlowGraph } from "./FlowGraph";
import { flowLayout, type FlowHealthSlice } from "./flowLayout";
import { ResourceStrip } from "./ResourceStrip";
import "./flow.css";

/** The `flow.health` slice; undefined until UiHost publishes it (M.ORCH-T4702), so every line is drawn neutral. */
const useFlowHealth = (): FlowHealthSlice | undefined => undefined;

/** Whether the window is shown; a hidden one stops the lines moving. */
function usePageVisible(): boolean {
  const [visible, setVisible] = useState(() => document.visibilityState !== "hidden");
  useEffect(() => {
    const changed = () => {
      setVisible(document.visibilityState !== "hidden");
    };
    document.addEventListener("visibilitychange", changed);
    return () => {
      document.removeEventListener("visibilitychange", changed);
    };
  }, []);
  return visible;
}

/**
 * The Flow area's resource strip (M.ORCH-T3979), its graph (M.ORCH-T3967) and its table of open CLIs (M.ORCH-T3981) over `flow.topology` and
 * `flow.metrics`. The area isn't kept alive, so it is subscribed to `flow.metrics` (and UiHost samples) only while the
 * Flow tab shows.
 */
export function FlowArea() {
  const topology = host.useHostState("flow.topology");
  const metrics = host.useHostState("flow.metrics");
  const health = useFlowHealth();
  const visible = usePageVisible();
  const frame = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(0);

  useEffect(() => {
    const element = frame.current;
    if (!element) return;
    const observer = new ResizeObserver(() => {
      setWidth(element.clientWidth);
    });
    observer.observe(element);
    return () => {
      observer.disconnect();
    };
  }, []);

  const layout = useMemo(() => flowLayout(topology, metrics, health, width), [topology, metrics, health, width]);

  return (
    <>
      <ResourceStrip />
      <div className="orch-flow__frame" ref={frame} data-testid="flow-graph">
        {layout.columns.length === 0 ? (
          <EmptyState
            title={topology ? "Nothing to show" : "Connecting to the backend..."}
            description={topology ? "No process reports any flow yet." : undefined}
          />
        ) : (
          <FlowGraph layout={layout} animate={visible} />
        )}
      </div>
      <CliTable topology={topology} metrics={metrics} />
    </>
  );
}
