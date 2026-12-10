import { FLOW_HEADER, FLOW_MARGIN, rateText, type FlowLayout } from "./flowLayout";

/**
 * The Flow graph drawn from its layout (M.ORCH-T3967): a column per machine with its name on top, a box per process, and
 * a line per edge whose width follows its rate and whose colour its health. A line carrying data moves; `animate` false
 * stops every line (the window hidden).
 */
export function FlowGraph({ layout, animate }: { readonly layout: FlowLayout; readonly animate: boolean }) {
  return (
    <svg
      className="orch-flow__svg"
      width={layout.w}
      height={layout.h}
      role="img"
      aria-label="Flow graph"
      data-animate={animate ? "" : undefined}
    >
      {layout.columns.map((column) => (
        <g key={column.id} className="orch-flow__column" data-tone={column.tone}>
          <rect x={column.x} y={0} width={column.w} height={layout.h} rx={6} />
          <text x={column.x + 10} y={FLOW_MARGIN + FLOW_HEADER / 2 + 4}>
            {column.label}
          </text>
        </g>
      ))}
      {layout.lines.map((line) => (
        <path
          key={line.id}
          className="orch-flow__line"
          data-tone={line.tone}
          data-kind={line.kind}
          data-moving={line.rate > 0 ? "" : undefined}
          data-unmeasured={line.measured ? undefined : ""}
          d={line.d}
          strokeWidth={line.width}
        >
          <title>{`${line.kind}: ${line.from} > ${line.to}${line.measured ? `, ${rateText(line.rate)}` : ", not counted"}`}</title>
        </path>
      ))}
      {layout.boxes.map((box) => (
        <g key={box.id} className="orch-flow__box" data-tone={box.tone} data-kind={box.kind}>
          <title>{box.id}</title>
          <rect x={box.x} y={box.y} width={box.w} height={box.h} rx={4} />
          <foreignObject x={box.x + 6} y={box.y} width={Math.max(0, box.w - 12)} height={box.h}>
            <span className="orch-flow__label">{box.label}</span>
          </foreignObject>
        </g>
      ))}
    </svg>
  );
}
