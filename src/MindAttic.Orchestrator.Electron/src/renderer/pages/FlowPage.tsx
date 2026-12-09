import { EmptyState, Toolbar } from "@mindattic/electron-react";
import { openRoute } from "../app/routes";

/**
 * The Flow area: its strip, then a placeholder until its graph lands (M.ORCH-T3967). The strip's Memory guard opens
 * panel/guard (M.ORCH-T3906).
 */
export function FlowPage() {
  return (
    <>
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
      <EmptyState title="Flow" description="The flow graph isn't in this app yet." />
    </>
  );
}
