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
  /** Estimated chance, 0 to 1, of a spill in the next 24 hours. Absent when there is no estimate. */
  risk?: number;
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
  risk?: RiskEstimate;
}

/** An estimate with the inputs it was made from. */
export interface RiskEstimate {
  chance: number;
  asOf: string;
  gaugeId: string;
  rain6Hours: number;
  rain24Hours: number;
  rainPrevious6Days: number;
  hoursSinceLastSpill?: number;
  spillRate: number;
}

export interface MethodScores {
  precision: number;
  recall: number;
  calibrationError?: number;
}

/** How the model did when tested. */
export interface ModelFile {
  trainedAt: string;
  /** Estimates at or above this are flagged as higher risk. */
  threshold: number;
  testFrom: string;
  testTo: string;
  testCases: number;
  spillShare: number;
  model: MethodScores;
  baseline: MethodScores;
  /** The model's precision when made to catch as many spills as the baseline. */
  precisionAtBaselineRecall: number;
  calibration: CalibrationBand[];
}

/** How often a spill followed when the estimate was between two values. */
export interface CalibrationBand {
  from: number;
  to: number;
  count: number;
  observed: number;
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
