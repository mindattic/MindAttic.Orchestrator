/** WPF's window zoom (the library's ZoomLevel): 80% to 200% in steps of 10%. */
export const ZOOM = { min: 0.8, max: 2, step: 0.1 } as const;

/** `factor` within ZOOM's bounds, rounded to two places so repeated steps never drift; a NaN is 100%. */
export function clampZoom(factor: number): number {
  return Number.isNaN(factor) ? 1 : Math.round(Math.min(Math.max(factor, ZOOM.min), ZOOM.max) * 100) / 100;
}

/** The factor one step in (+1) or out (-1) from `factor`. */
export function steppedZoom(factor: number, by: 1 | -1): number {
  return clampZoom(factor + by * ZOOM.step);
}
