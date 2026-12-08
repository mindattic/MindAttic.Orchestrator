import { Chart } from "@mindattic/electron-react/rich";
import { useMemo } from "react";
import { host } from "../host";
import { chartOf } from "../sidebar/loginCards";
import { usageChartData } from "./usageChart";

const percentText = (value: number) => `${String(Math.round(value))}%`;

/**
 * The CLI's login's usage chart under the terminal (WPF's TerminalUsageChart, drawn compact): the window's use in its pace
 * tones, the pace line, the projection to the reset, the login's own cutoff marked, and the predicted end as its one label.
 */
export function UsageStrip({ login, height }: { readonly login: string; readonly height: number }) {
  const chart = chartOf(host.useHostState("charts")?.charts, login);
  const data = useMemo(() => usageChartData(chart), [chart]);
  if (!data || height <= 0) return null;
  return (
    <div className="orch-terminal-page__usage" style={{ height }}>
      <Chart
        type="sparkline"
        time
        height={height}
        x={data.x}
        series={data.lines}
        label={`${data.what} utilization${data.caption ? `: ${data.caption}` : ""}`}
        yMin={0}
        yMax={data.yMax}
        formatValue={percentText}
        thresholds={data.thresholds}
      />
      {data.caption && (
        <span className="orch-terminal-page__usage-caption" aria-hidden>
          {data.what} {data.caption}
        </span>
      )}
    </div>
  );
}
