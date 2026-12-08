import { AreaTabs } from "@mindattic/electron-shell";

/**
 * The top-level tabs (Code, Tickets, Flow) as the phone layout's bottom bar (M.ORCH-T3902): the kit's area tabs under the
 * touch bar, each tab an even share of the width and touch high; phone.css hides the strip under the title bar meanwhile.
 */
export function TopTabs() {
  return (
    <nav className="orch-toptabs" data-testid="area-bar">
      <AreaTabs />
    </nav>
  );
}
