import { EmptyState } from "@mindattic/electron-react";
import { useEffect, useMemo, useRef, useState } from "react";
import { host } from "../host";
import { CliTable } from "./CliTable";
import { FlowDetail } from "./FlowDetail";
import { FlowGraph } from "./FlowGraph";
import { recordSample, type FlowHistory, type FlowSelection } from "./flowHistory";
import { flowLayout } from "./flowLayout";
import { ResourceStrip } from "./ResourceStrip";
import "./flow.css";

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
 * The Flow area's resource strip (M.ORCH-T3979), its graph (M.ORCH-T3967) and its table of open CLIs (M.ORCH-T3981) over `flow.topology`,
 * `flow.metrics` and `flow.health` (M.ORCH-T4702; every box and line neutral until UiHost publishes it). The area isn't kept alive, so it is subscribed to `flow.metrics` (and UiHost samples) only while the
 * Flow tab shows. A click on a box or a line opens its detail drawer (M.ORCH-T3978), whose history is kept here from the
 * `flow.metrics` samples seen while the tab shows.
 */
export function FlowArea() {
  const topology = host.useHostState("flow.topology");
  const metrics = host.useHostState("flow.metrics");
  const health = host.useHostState("flow.health");
  const visible = usePageVisible();
  const frame = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(0);
  const [selected, setSelected] = useState<FlowSelection | undefined>(undefined);
  const [history, setHistory] = useState<FlowHistory>([]);
  const [sampled, setSampled] = useState(metrics);
  if (sampled !== metrics) {
    setSampled(metrics);
    setHistory(recordSample(history, metrics));
  }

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
      <div className="orch-flow__body">
        <div className="orch-flow__frame" ref={frame} data-testid="flow-graph">
          {layout.columns.length === 0 ? (
            <EmptyState
              title={topology ? "Nothing to show" : "Connecting to the backend..."}
              description={topology ? "No process reports any flow yet." : undefined}
            />
          ) : (
            <FlowGraph layout={layout} animate={visible} selected={selected} onSelect={setSelected} />
          )}
        </div>
        {selected && (
          <FlowDetail
            selection={selected}
            topology={topology}
            metrics={metrics}
            health={health}
            history={history}
            onClose={() => {
              setSelected(undefined);
            }}
          />
        )}
      </div>
      <CliTable topology={topology} metrics={metrics} />
    </>
  );
}
