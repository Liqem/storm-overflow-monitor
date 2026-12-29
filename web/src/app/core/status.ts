import { OverflowSummary } from './models';

export type Category = 'spilling' | 'recent' | 'quiet' | 'offline';

export interface CategoryStyle {
  id: Category;
  label: string;
  colour: string;
  /** Marker radius in pixels, so that categories differ by more than colour. */
  radius: number;
  hollow: boolean;
}

/** Listed in order of importance: the first is drawn on top and listed first. */
export const CATEGORIES: readonly CategoryStyle[] = [
  { id: 'spilling', label: 'Spilling at last update', colour: '#c62828', radius: 8, hollow: false },
  { id: 'recent', label: 'Spilled in last 24 hours', colour: '#e8a200', radius: 6, hollow: false },
  { id: 'quiet', label: 'No recent spill', colour: '#2a78d6', radius: 4, hollow: false },
  { id: 'offline', label: 'Monitor offline', colour: '#5f6368', radius: 4, hollow: true },
];

const DAY_MS = 24 * 60 * 60 * 1000;

/** `asOf` is when the data was exported, so that an old copy is not reinterpreted against today. */
export function categorise(overflow: OverflowSummary, asOf: string): Category {
  if (overflow.status === -1) {
    return 'offline';
  }

  if (overflow.status === 1) {
    return 'spilling';
  }

  const ended = overflow.lastSpillEnd;
  return ended && Date.parse(asOf) - Date.parse(ended) <= DAY_MS ? 'recent' : 'quiet';
}

export function styleOf(category: Category): CategoryStyle {
  return CATEGORIES.find((c) => c.id === category)!;
}

export function titleOf(overflow: OverflowSummary): string {
  return overflow.name ?? overflow.watercourse ?? overflow.id;
}
