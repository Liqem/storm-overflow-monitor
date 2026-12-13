/** The shapes of the files written by the pipeline's exporter. */

export interface OverflowSummary {
  id: string;
  company: string;
  name?: string;
  lat?: number;
  lon?: number;
  watercourse?: string;
  /** 1 discharging, 0 not discharging, -1 monitor offline. */
  status: number;
  statusSince?: string;
  lastSeen: string;
  lastSpillStart?: string;
  lastSpillEnd?: string;
  /** Recent days with a discharge, as [first, last] day numbers counted from 1 January 1970. */
  spillDays?: [number, number][];
  bucket: number;
}

export interface OverflowsFile {
  generatedAt: string;
  overflows: OverflowSummary[];
}

export interface SourceStatus {
  name: string;
  succeeded: boolean;
  lastAttempt: string;
  lastSuccess?: string;
}

export interface StatusFile {
  generatedAt: string;
  collectingSince?: string;
  sources: SourceStatus[];
}

export interface MatchedGauge {
  id: string;
  km: number;
}

export interface Spill {
  start: string;
  end?: string;
  startEstimated?: boolean;
  endEstimated?: boolean;
}

export interface OverflowHistory {
  gauges: MatchedGauge[];
  spills: Spill[];
}

export type HistoryFile = Record<string, OverflowHistory>;

export interface RainSeries {
  id: string;
  source: string;
  name?: string;
  start: string;
  /** Millimetres in each hour from `start`; null where the gauge sent nothing. */
  hourly: (number | null)[];
}
