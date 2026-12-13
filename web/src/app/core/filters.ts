import { OverflowSummary } from './models';
import { CATEGORIES, Category, categorise, titleOf } from './status';

export interface Filters {
  company: string;
  river: string;
  /** Dates as yyyy-mm-dd, empty when unset. */
  from: string;
  to: string;
  categories: ReadonlySet<Category>;
  /** Only those the model flags as at higher risk of spilling next. */
  flaggedOnly: boolean;
}

export function noFilters(): Filters {
  return {
    company: '',
    river: '',
    from: '',
    to: '',
    categories: new Set(CATEGORIES.map((c) => c.id)),
    flaggedOnly: false,
  };
}

export interface CategorisedOverflow {
  overflow: OverflowSummary;
  category: Category;
}

const DAY_MS = 24 * 60 * 60 * 1000;

export function dayNumber(date: string): number {
  return Math.floor(Date.parse(date) / DAY_MS);
}

/** True when any recorded discharge day falls in the range. Either end may be left open. */
export function spilledBetween(overflow: OverflowSummary, from: string, to: string): boolean {
  if (!from && !to) {
    return true;
  }

  const first = from ? dayNumber(from) : -Infinity;
  const last = to ? dayNumber(to) : Infinity;
  return (overflow.spillDays ?? []).some(([start, end]) => start <= last && end >= first);
}

/** Applies every filter except the status one, so the legend can count what each status would show. */
export function matchIgnoringStatus(
  overflows: readonly OverflowSummary[],
  filters: Filters,
  asOf: string,
): CategorisedOverflow[] {
  const river = filters.river.trim().toLowerCase();

  return overflows
    .filter(
      (o) =>
        (!filters.company || o.company === filters.company) &&
        (!river || (o.watercourse ?? '').toLowerCase().includes(river)) &&
        spilledBetween(o, filters.from, filters.to),
    )
    .map((overflow) => ({ overflow, category: categorise(overflow, asOf) }));
}

export function byImportance(a: CategorisedOverflow, b: CategorisedOverflow): number {
  const rank = (c: Category) => CATEGORIES.findIndex((style) => style.id === c);
  return (
    rank(a.category) - rank(b.category) || titleOf(a.overflow).localeCompare(titleOf(b.overflow))
  );
}

export function isFlagged(overflow: OverflowSummary, threshold: number | undefined): boolean {
  return threshold !== undefined && overflow.risk !== undefined && overflow.risk >= threshold;
}

export function byRisk(a: CategorisedOverflow, b: CategorisedOverflow): number {
  return (b.overflow.risk ?? 0) - (a.overflow.risk ?? 0) || byImportance(a, b);
}

export function distinctSorted(values: (string | undefined)[]): string[] {
  return [...new Set(values.filter((v): v is string => !!v))].sort((a, b) => a.localeCompare(b));
}
