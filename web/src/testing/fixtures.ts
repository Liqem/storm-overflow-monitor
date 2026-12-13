/** Made-up data in the shape the exporter writes, for tests only. None of it is real. */
import type {
  HistoryFile,
  ModelFile,
  OverflowSummary,
  OverflowsFile,
  RainSeries,
  StatusFile,
} from '../app/core/models';

export const AS_OF = '2026-03-10T12:00:00Z';

const day = (date: string) => Date.parse(date) / 86_400_000;

export function overflow(id: string, extra: Partial<OverflowSummary> = {}): OverflowSummary {
  return { id, company: 'Test Water', status: 0, lastSeen: AS_OF, bucket: 1, ...extra };
}

export const OVERFLOWS: OverflowsFile = {
  generatedAt: AS_OF,
  overflows: [
    overflow('T1', {
      status: 1,
      watercourse: 'River Alpha',
      lat: 50.72,
      lon: -3.53,
      statusSince: '2026-03-10T09:00:00Z',
      lastSpillStart: '2026-03-10T09:00:00Z',
      spillDays: [[day('2026-03-10'), day('2026-03-10')]],
    }),
    overflow('T2', {
      company: 'Other Water',
      watercourse: 'River Beta',
      lat: 52.5,
      lon: -1.9,
      risk: 0.62,
      lastSpillStart: '2026-03-10T01:00:00Z',
      lastSpillEnd: '2026-03-10T02:00:00Z',
      spillDays: [[day('2026-03-10'), day('2026-03-10')]],
    }),
    overflow('T3', {
      watercourse: 'River Gamma',
      lat: 53.8,
      lon: -1.5,
      lastSpillStart: '2026-03-01T01:00:00Z',
      lastSpillEnd: '2026-03-01T02:00:00Z',
      spillDays: [[day('2026-03-01'), day('2026-03-01')]],
    }),
    overflow('T4', { status: -1, name: 'TEST OFFLINE CSO' }),
  ],
};

export const STATUS: StatusFile = {
  generatedAt: AS_OF,
  collectingSince: '2026-03-01T00:00:00Z',
  sources: [{ name: 'Test Water', succeeded: true, lastAttempt: AS_OF, lastSuccess: AS_OF }],
};

export const HISTORY: HistoryFile = {
  T2: {
    gauges: [
      { id: 'ea-silent', km: 1 },
      { id: 'ea-1', km: 2 },
    ],
    spills: [],
    risk: {
      chance: 0.62,
      asOf: '2026-03-10T12:00:00Z',
      gaugeId: 'ea-1',
      rain6Hours: 1.2,
      rain24Hours: 8,
      rainPrevious6Days: 20,
      hoursSinceLastSpill: 10,
      spillRate: 0.15,
    },
  },
  T1: {
    gauges: [
      { id: 'ea-1', km: 1.2 },
      { id: 'ea-2', km: 3.4 },
    ],
    spills: [
      { start: '2026-02-20T00:00:00Z', end: '2026-03-01T00:00:00Z', endEstimated: true },
      { start: '2026-03-10T09:00:00Z' },
    ],
  },
};

export const MODEL: ModelFile = {
  trainedAt: '2026-01-01T00:00:00Z',
  threshold: 0.3,
  testFrom: '2026-01-01T00:00:00Z',
  testTo: '2026-02-28T00:00:00Z',
  testCases: 1000,
  spillShare: 0.1,
  model: { precision: 0.5, recall: 0.4, calibrationError: 0.02 },
  baseline: { precision: 0.3, recall: 0.2 },
  precisionAtBaselineRecall: 0.7,
  calibration: [
    { from: 0, to: 0.1, count: 900, observed: 0.03 },
    { from: 0.6, to: 0.7, count: 100, observed: 0.5 },
  ],
};

export const RAIN: RainSeries = {
  id: 'ea-1',
  source: 'Environment Agency',
  start: '2026-03-10T07:00:00Z',
  hourly: [0.4, null, 1.2, 0, 0.2],
};
