import { useEffect, useRef } from "react";

export interface CompletionRow {
  readonly key: string;
  readonly label: string;
  readonly detail?: string;
}

export interface CompletionPopupProps {
  readonly label: string;
  readonly rows: readonly CompletionRow[];
  readonly active: number;
  /** Shown when there are no rows, e.g. while a search runs. */
  readonly emptyText: string;
  readonly onPick: (index: number) => void;
  readonly onHover: (index: number) => void;
}

/**
 * The list over the composer for @ file mentions and slash commands (M.ORCH-T3675). The textarea keeps focus and its
 * keys drive the highlight; a click picks a row without taking focus from the box.
 */
export function CompletionPopup({ label, rows, active, emptyText, onPick, onHover }: CompletionPopupProps) {
  const list = useRef<HTMLUListElement>(null);

  useEffect(() => {
    list.current?.children.item(active)?.scrollIntoView({ block: "nearest" });
  }, [active]);

  return (
    <div className="orch-composer__popup" data-testid="chat-composer-popup">
      {rows.length === 0 ? (
        <div className="orch-composer__popup-empty orch-chat__meta">{emptyText}</div>
      ) : (
        <ul ref={list} className="orch-composer__popup-list" role="listbox" aria-label={label}>
          {rows.map((row, index) => (
            <li
              key={row.key}
              role="option"
              aria-selected={index === active}
              className={index === active ? "orch-composer__popup-row orch-composer__popup-row--active" : "orch-composer__popup-row"}
              onMouseDown={(event) => {
                event.preventDefault();
                onPick(index);
              }}
              onMouseEnter={() => {
                onHover(index);
              }}
            >
              <span className="orch-composer__popup-label">{row.label}</span>
              {row.detail && <span className="orch-composer__popup-detail orch-chat__meta">{row.detail}</span>}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
