import type { CSSProperties } from "react";
import { Badge } from "@mindattic/electron-react";
import { nodeColour, nodeColours, tabStatusBadge, tabStatusBadgeNames, taskStates } from "../theme/variants";

const swatch = (colour: string): CSSProperties => ({ ["--orch-swatch" as string]: colour });

export function VariantsPage() {
  return (
    <div className="orch-variants">
      <section className="orch-variants__section">
        <h2 className="orch-variants__title">Tab status</h2>
        <div className="orch-variants__row">
          {tabStatusBadgeNames().map((name) => (
            <span key={name} className="orch-variants__item">
              <Badge {...tabStatusBadge(name)} />
              {name}
            </span>
          ))}
        </div>
      </section>
      <section className="orch-variants__section">
        <h2 className="orch-variants__title">Task states</h2>
        <div className="orch-variants__row">
          {Object.entries(taskStates).map(([name, spec]) => (
            <span key={name} className="orch-variants__item">
              <span className="orch-variants__swatch" style={swatch(spec.colour)} />
              {spec.label}
            </span>
          ))}
        </div>
      </section>
      <section className="orch-variants__section">
        <h2 className="orch-variants__title">Node colours</h2>
        <div className="orch-variants__row">
          {nodeColours.map((hex, slot) => (
            <span key={hex} className="orch-variants__item">
              <span className="orch-variants__swatch" style={swatch(nodeColour(slot))} />
              {hex}
            </span>
          ))}
        </div>
      </section>
    </div>
  );
}
