import type { CSSProperties } from "react";
import type { PresenceMark } from "../../tabs/tabStrip";

/** Every other mesh node that has a CLI on screen, from the presence slice: a mark in its colour, its name on hover. */
export function PresenceMarks({ marks }: { readonly marks: readonly PresenceMark[] | undefined }) {
  if (!marks || marks.length === 0) return null;
  return (
    <span
      className="orch-presence-marks"
      aria-label={`On screen on ${marks.map((m) => m.name || m.machine).join(", ")}`}
    >
      {marks.map((mark) => (
        <span
          key={mark.machine}
          className="orch-presence-mark"
          title={mark.name || mark.machine}
          style={{ "--orch-machine-colour": mark.colour ?? "var(--ma-muted)" } as CSSProperties}
        />
      ))}
    </span>
  );
}
