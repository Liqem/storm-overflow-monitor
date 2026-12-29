import { describe, expect, it } from 'vitest';
import { AS_OF, HISTORY, OVERFLOWS, RAIN, STATUS, overflow } from '../../testing/fixtures';
import { axisMaximum, barSize, rainBars, spillBands } from './chart';
import {
  byImportance,
  byRisk,
  distinctSorted,
  isFlagged,
  matchIgnoringStatus,
  noFilters,
  spilledBetween,
} from './filters';
import { formatDateTime, formatDay, formatDuration, formatPercent } from './format';
import { warnings } from './freshness';
import { categorise, styleOf, titleOf } from './status';

const HOUR = 3_600_000;
const [live, recent, old, offline] = OVERFLOWS.overflows;

describe('status', () => {
  it('sorts overflows into the four categories', () => {
    expect(OVERFLOWS.overflows.map((o) => categorise(o, AS_OF))).toEqual([
      'spilling',
      'recent',
      'quiet',
      'offline',
    ]);
  });

  it('counts a spill that ended exactly a day ago as recent', () => {
    const boundary = overflow('B', { lastSpillEnd: '2026-03-09T12:00:00Z' });
    const older = overflow('C', { lastSpillEnd: '2026-03-09T11:59:00Z' });

    expect(categorise(boundary, AS_OF)).toBe('recent');
    expect(categorise(older, AS_OF)).toBe('quiet');
    expect(categorise(overflow('D'), AS_OF)).toBe('quiet');
  });

  it('titles an overflow by name, then water, then id', () => {
    expect([offline, live, overflow('Z9')].map(titleOf)).toEqual([
      'TEST OFFLINE CSO',
      'River Alpha',
      'Z9',
    ]);
    expect(styleOf('offline').hollow).toBe(true);
  });
});

describe('filters', () => {
  const match = (change: object) =>
    matchIgnoringStatus(OVERFLOWS.overflows, { ...noFilters(), ...change }, AS_OF).map(
      (item) => item.overflow.id,
    );

  it('filters by company and by part of a river name', () => {
    expect(match({ company: 'Other Water' })).toEqual(['T2']);
    expect(match({ river: ' alpha ' })).toEqual(['T1']);
    expect(match({})).toEqual(['T1', 'T2', 'T3', 'T4']);
  });

  it('filters by the days on which there was a spill', () => {
    expect(match({ from: '2026-03-05' })).toEqual(['T1', 'T2']);
    expect(match({ to: '2026-03-05' })).toEqual(['T3']);
    expect(match({ from: '2026-03-01', to: '2026-03-01' })).toEqual(['T3']);
    expect(spilledBetween(offline, '', '')).toBe(true);
    expect(spilledBetween(offline, '2026-03-01', '')).toBe(false);
  });

  it('lists live spills first', () => {
    const items = matchIgnoringStatus(OVERFLOWS.overflows, noFilters(), AS_OF);

    expect(
      items
        .reverse()
        .sort(byImportance)
        .map((i) => i.overflow.id),
    ).toEqual(['T1', 'T2', 'T3', 'T4']);
  });

  it('flags estimates at or above the threshold and ranks by them', () => {
    expect(isFlagged(recent, 0.62)).toBe(true);
    expect(isFlagged(recent, 0.7)).toBe(false);
    expect(isFlagged(recent, undefined)).toBe(false);
    expect(isFlagged(live, 0)).toBe(false);

    const items = matchIgnoringStatus(OVERFLOWS.overflows, noFilters(), AS_OF);
    expect(items.sort(byRisk)[0].overflow.id).toBe('T2');
  });

  it('gives distinct values in order', () => {
    expect(distinctSorted(['b', undefined, 'a', 'b'])).toEqual(['a', 'b']);
    expect(old.watercourse).toBe('River Gamma');
    expect(recent.company).toBe('Other Water');
  });
});

describe('formatting', () => {
  it('shows times in UK local time', () => {
    // Summer time: one hour ahead of UTC.
    expect(formatDateTime('2026-07-01T12:00:00Z')).toContain('13:00');
    expect(formatDay('2026-07-01T12:00:00Z')).toBe('1 Jul');
  });

  it('rounds percentages without claiming certainty', () => {
    expect([0, 0.004, 0.625, 0.999].map(formatPercent)).toEqual([
      'under 1%',
      'under 1%',
      '63%',
      'over 99%',
    ]);
  });

  it('describes durations in the largest sensible units', () => {
    expect(formatDuration(5 * 60_000)).toBe('5 min');
    expect(formatDuration(3 * HOUR + 20 * 60_000)).toBe('3 h 20 min');
    expect(formatDuration(50 * HOUR)).toBe('2 days 2 h');
    expect(formatDuration(-1)).toBe('0 min');
  });
});

describe('warnings', () => {
  const now = Date.parse(AS_OF);

  it('says nothing when the data is fresh', () => {
    expect(warnings(STATUS, now + 11 * HOUR)).toEqual([]);
  });

  it('reports stale data and unavailable sources', () => {
    const status = {
      ...STATUS,
      sources: [
        { name: 'A', succeeded: false, lastAttempt: AS_OF, lastSuccess: AS_OF },
        { name: 'B', succeeded: false, lastAttempt: AS_OF },
      ],
    };

    const messages = warnings(status, now + 13 * HOUR);

    expect(messages).toHaveLength(3);
    expect(messages[0]).toContain('out of date');
    expect(messages[1]).toContain('A was unavailable');
    expect(messages[2]).toContain('No data from it is shown');
  });
});

describe('chart', () => {
  const window = { from: Date.parse('2026-03-10T07:00:00Z'), to: Date.parse(AS_OF) };

  it('makes one bar per hour and keeps gaps', () => {
    expect(rainBars(RAIN, window).map((b) => b.millimetres)).toEqual([0.4, null, 1.2, 0, 0.2]);
    expect(rainBars(undefined, window).every((b) => b.millimetres === null)).toBe(true);
  });

  it('totals by day for long windows', () => {
    const month = { from: window.to - 30 * 24 * HOUR, to: window.to };

    const bars = rainBars(RAIN, month);

    expect(barSize(month)).toBe(24 * HOUR);
    expect(bars.at(-1)!.millimetres).toBeCloseTo(1.8);
    expect(bars[0].millimetres).toBeNull();
  });

  it('clips spills to the window and runs open ones to its end', () => {
    expect(spillBands(HISTORY['T1'].spills, window)).toEqual([
      { start: Date.parse('2026-03-10T09:00:00Z'), end: window.to },
    ]);
  });

  it('rounds the axis up to a tidy number', () => {
    const bar = (millimetres: number | null) => ({ start: 0, end: 1, millimetres });

    expect(axisMaximum([bar(null)])).toBe(1);
    expect(axisMaximum([bar(3.2)])).toBe(5);
    expect(axisMaximum([bar(700.5)])).toBe(701);
  });
});
