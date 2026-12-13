import { RainSeries, Spill } from './models';

const HOUR_MS = 60 * 60 * 1000;
const DAY_MS = 24 * HOUR_MS;

export interface RainBar {
  start: number;
  end: number;
  /** Null when the gauge sent nothing in the whole period. */
  millimetres: number | null;
}

export interface SpillBand {
  start: number;
  end: number;
}

export interface TimeWindow {
  from: number;
  to: number;
}

/** Hourly bars for short windows, daily (UTC) ones beyond a week so they stay readable. */
export function barSize(window: TimeWindow): number {
  return window.to - window.from <= 7 * DAY_MS ? HOUR_MS : DAY_MS;
}

export function rainBars(series: RainSeries | undefined, window: TimeWindow): RainBar[] {
  const size = barSize(window);
  const first = series ? Date.parse(series.start) : 0;
  const bars: RainBar[] = [];

  for (let start = Math.floor(window.from / size) * size; start < window.to; start += size) {
    let total: number | null = null;
    for (let hour = start; series && hour < start + size; hour += HOUR_MS) {
      const value = series.hourly[Math.round((hour - first) / HOUR_MS)];
      if (value !== null && value !== undefined) {
        total = (total ?? 0) + value;
      }
    }

    bars.push({ start, end: start + size, millimetres: total });
  }

  return bars;
}

/** The parts of each spill that fall inside the window. An open spill runs to the end of it. */
export function spillBands(spills: readonly Spill[], window: TimeWindow): SpillBand[] {
  return spills
    .map((s) => ({
      start: Math.max(Date.parse(s.start), window.from),
      end: Math.min(s.end ? Date.parse(s.end) : window.to, window.to),
    }))
    .filter((band) => band.end > band.start);
}

/** A round number at or above the largest bar, so the axis labels are easy to read. */
export function axisMaximum(bars: readonly RainBar[]): number {
  const largest = Math.max(0, ...bars.map((b) => b.millimetres ?? 0));
  return [1, 2, 5, 10, 20, 50, 100, 200, 500].find((step) => step >= largest) ?? Math.ceil(largest);
}
