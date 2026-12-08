import { Chart } from "@mindattic/electron-react/rich";
import { host } from "../host";
import { chartOf } from "../sidebar/loginCards";
import { usageChartData } from "./usageChart";

/** The CLI's login's usage line over the terminal (WPF's TerminalUsageChart), with the login's own cutoff marked. */
export function UsageStrip({ login, height }: { readonly login: string; readonly height: number }) {
  const data = usageChartData(chartOf(host.useHostState("charts")?.charts, login));
  if (!data || height <= 0) return null;
  return (
    <div className="orch-terminal-page__usage" style={{ height }}>
      <Chart
        type="sparkline"
        time
        height={height}
        x={data.x}
        series={[{ label: `${data.what} use`, data: data.percent, color: "accent" }]}
        label={`${data.what} utilization`}
        yMin={0}
        yMax={100}
        formatValue={(value) => `${String(Math.round(value))}%`}
        thresholds={[{ value: data.cutoffPercent, label: `${data.what} cutoff`, severity: "warn" }]}
      />
    </div>
  );
}
