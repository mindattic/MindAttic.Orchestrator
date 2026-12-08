import { Button, EmptyState } from "@mindattic/electron-react";
import { useEffect, useMemo, useRef, useState } from "react";
import { host } from "../host";
import {
  MAP_HEADER,
  mapLayout,
  mapTone,
  requiresArrows,
  zoomRoots,
  zoomTrail,
  type MapBox,
  type MapSize,
} from "./mapLayout";
import { expandedKeysOf, idOfKey, ticketNodes, type TicketFilter, type TicketTreeSlice } from "./ticketNodes";
import "./ticketMap.css";

const center = (box: MapBox) => ({ x: box.x + box.w / 2, y: box.y + box.h / 2 });

/**
 * The hierarchy map (M.ORCH-T3917): the same tree as nodes within nodes, each repo and epic a box holding its features,
 * stories and tasks, sized by `size` and coloured by status, with the requires arrows of the selected ticket. A click on a
 * box with children zooms into it (loading them through cmd.tickets.expand when they aren't yet) and selects it; a click on
 * a leaf opens it; the trail above zooms back out.
 */
export function TicketMap({
  slice,
  filter,
  size,
  selectedKey,
  onOpen,
}: {
  readonly slice: TicketTreeSlice | undefined;
  readonly filter: TicketFilter;
  readonly size: MapSize;
  readonly selectedKey: string | undefined;
  readonly onOpen: (id: string) => void;
}) {
  const expand = host.useHostCall("cmd.tickets.expand");
  const roots = useMemo(() => ticketNodes(slice, filter), [slice, filter]);
  const [zoom, setZoom] = useState<string | null>(null);
  const frame = useRef<HTMLDivElement>(null);
  const [area, setArea] = useState({ w: 0, h: 0 });

  useEffect(() => {
    const element = frame.current;
    if (!element) return;
    const observer = new ResizeObserver(() => {
      setArea({ w: element.clientWidth, h: element.clientHeight });
    });
    observer.observe(element);
    return () => {
      observer.disconnect();
    };
  }, []);

  const shown = useMemo(() => zoomRoots(roots, zoom), [roots, zoom]);
  const boxes = useMemo(() => mapLayout(shown, { x: 0, y: 0, w: area.w, h: area.h }, size), [shown, area, size]);
  const arrows = useMemo(() => requiresArrows(boxes, selectedKey), [boxes, selectedKey]);
  const trail = zoomTrail(roots, zoom);

  const choose = (box: MapBox) => {
    const opens = box.node && (box.node.expandable || box.node.childCount > 0);
    if (!box.node || opens) {
      if (!expandedKeysOf(slice).has(box.key)) void expand.call({ id: idOfKey(box.key) });
      setZoom(box.key);
    }
    if (box.node) onOpen(box.node.id);
  };

  return (
    <div className="orch-ticket-map">
      <nav className="orch-ticket-map__trail" aria-label="Map zoom">
        <Button
          variant="ghost"
          size="sm"
          disabled={zoom === null}
          onClick={() => {
            setZoom(null);
          }}
        >
          All repos
        </Button>
        {trail.map((node) => (
          <Button
            key={node.key}
            variant="ghost"
            size="sm"
            disabled={node.key === zoom}
            onClick={() => {
              setZoom(node.key);
            }}
          >
            {node.data?.kind === "ticket" ? node.data.node.id : node.label}
          </Button>
        ))}
      </nav>
      <div className="orch-ticket-map__frame" ref={frame}>
        {roots.length === 0 ? (
          <EmptyState title={slice ? "No tickets" : "Connecting to the backend..."} />
        ) : (
          <svg
            className="orch-ticket-map__svg"
            width={area.w}
            height={area.h}
            role="tree"
            aria-label="Ticket hierarchy map"
          >
            <defs>
              <marker
                id="orch-map-arrow"
                viewBox="0 0 10 10"
                refX="9"
                refY="5"
                markerWidth="7"
                markerHeight="7"
                orient="auto-start-reverse"
              >
                <path d="M0,0 L10,5 L0,10 z" className="orch-ticket-map__arrowhead" />
              </marker>
            </defs>
            {boxes.map((box) => (
              <g
                key={box.key}
                className="orch-ticket-map__box"
                data-tone={mapTone(box)}
                data-depth={box.depth}
                data-selected={box.key === selectedKey ? "" : undefined}
                role="treeitem"
                aria-label={box.label}
                aria-selected={box.key === selectedKey}
                tabIndex={0}
                onClick={(event) => {
                  event.stopPropagation();
                  choose(box);
                }}
                onKeyDown={(event) => {
                  if (event.key !== "Enter" && event.key !== " ") return;
                  event.preventDefault();
                  choose(box);
                }}
              >
                <title>
                  {box.node
                    ? `${box.label} (${box.node.status}, ${String(box.node.leavesDone)}/${String(box.node.leaves)} done)`
                    : box.label}
                </title>
                <rect
                  x={box.x + 0.5}
                  y={box.y + 0.5}
                  width={Math.max(0, box.w - 1)}
                  height={Math.max(0, box.h - 1)}
                  rx={3}
                />
                {box.w > 40 && box.h >= MAP_HEADER - 4 ? (
                  <foreignObject x={box.x + 4} y={box.y + 1} width={box.w - 8} height={Math.min(box.h - 2, MAP_HEADER)}>
                    <span className="orch-ticket-map__label">{box.label}</span>
                  </foreignObject>
                ) : null}
              </g>
            ))}
            {arrows.map(({ from, to }) => {
              const a = center(from);
              const b = center(to);
              return (
                <line
                  key={to.key}
                  className="orch-ticket-map__arrow"
                  x1={a.x}
                  y1={a.y}
                  x2={b.x}
                  y2={b.y}
                  markerEnd="url(#orch-map-arrow)"
                />
              );
            })}
          </svg>
        )}
      </div>
    </div>
  );
}
