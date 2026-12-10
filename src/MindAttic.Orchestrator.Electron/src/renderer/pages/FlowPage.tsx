import { Toolbar } from "@mindattic/electron-react";
import { openRoute } from "../app/routes";
import { FlowArea } from "../flow/FlowArea";

/**
 * The Flow area: its strip, then the flow graph (M.ORCH-T3967). The strip's Memory guard opens panel/guard
 * (M.ORCH-T3906).
 */
export function FlowPage() {
  return (
    <div className="orch-flow">
      <Toolbar
        label="Flow"
        data-testid="flow-strip"
        items={[
          {
            id: "guard",
            label: "Memory guard",
            title: "The memory guard's level, what it holds and its lines",
            onClick: () => {
              openRoute({ kind: "panel", name: "guard" });
            },
          },
        ]}
      />
      <FlowArea />
    </div>
  );
}
