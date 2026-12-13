import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { DataService } from './core/data.service';
import {
  CategorisedOverflow,
  Filters,
  byImportance,
  byRisk,
  distinctSorted,
  isFlagged,
  matchIgnoringStatus,
  noFilters,
} from './core/filters';
import { formatDateTime, formatPercent } from './core/format';
import { warnings } from './core/freshness';
import { CATEGORIES, Category, categorise, styleOf, titleOf } from './core/status';
import { DetailPanel } from './detail/detail-panel';
import { OverflowMap } from './map/overflow-map';

/** A long list is slow to render and no use to anyone, so only the top of it is shown. */
export const LIST_LIMIT = 50;

@Component({
  selector: 'app-root',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [OverflowMap, DetailPanel],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  private readonly data = inject(DataService);
  private readonly window = inject(DOCUMENT).defaultView!;

  protected readonly snapshot = rxResource({ stream: () => this.data.snapshot() });
  private readonly modelFile = rxResource({ stream: () => this.data.model() });
  protected readonly model = computed(() =>
    this.modelFile.hasValue() ? (this.modelFile.value() ?? undefined) : undefined,
  );
  protected readonly filters = signal<Filters>(noFilters());
  /** Only matters on narrow screens, where the filters are folded away to leave room for the map. */
  protected readonly filtersOpen = signal(false);
  protected readonly selectedId = signal<string | null>(
    new URLSearchParams(this.window.location.search).get('overflow'),
  );

  protected readonly categories = CATEGORIES;
  protected readonly limit = LIST_LIMIT;
  protected readonly titleOf = titleOf;
  protected readonly styleOf = styleOf;
  protected readonly formatDateTime = formatDateTime;
  protected readonly formatPercent = formatPercent;

  private readonly loaded = computed(() =>
    this.snapshot.hasValue() ? this.snapshot.value() : undefined,
  );
  protected readonly generatedAt = computed(() => this.loaded()?.overflows.generatedAt ?? '');
  protected readonly collectingSince = computed(() => this.loaded()?.status.collectingSince);
  protected readonly warnings = computed(() => {
    const loaded = this.loaded();
    return loaded ? warnings(loaded.status, Date.now()) : [];
  });

  private readonly all = computed(() => this.loaded()?.overflows.overflows ?? []);
  protected readonly companies = computed(() => distinctSorted(this.all().map((o) => o.company)));
  protected readonly rivers = computed(() =>
    distinctSorted(
      this.all()
        .filter((o) => !this.filters().company || o.company === this.filters().company)
        .map((o) => o.watercourse),
    ),
  );
  /** The date picker reaches back as far as the export records spill days. */
  protected readonly earliestDate = computed(() => this.shiftDays(this.generatedAt(), -89));
  protected readonly latestDate = computed(() => this.shiftDays(this.generatedAt(), 0));

  private readonly matching = computed(() =>
    matchIgnoringStatus(this.all(), this.filters(), this.generatedAt()),
  );
  protected readonly flaggedCount = computed(
    () => this.matching().filter((i) => isFlagged(i.overflow, this.model()?.threshold)).length,
  );
  private readonly candidates = computed(() =>
    this.filters().flaggedOnly
      ? this.matching().filter((i) => isFlagged(i.overflow, this.model()?.threshold))
      : this.matching(),
  );
  protected readonly counts = computed(() => {
    const counts: Record<Category, number> = { spilling: 0, recent: 0, quiet: 0, offline: 0 };
    for (const item of this.candidates()) {
      counts[item.category]++;
    }
    return counts;
  });
  protected readonly visible = computed(() =>
    this.candidates().filter((item) => this.filters().categories.has(item.category)),
  );
  protected readonly listed = computed(() =>
    [...this.visible()]
      .sort(this.filters().flaggedOnly ? byRisk : byImportance)
      .slice(0, LIST_LIMIT),
  );

  /** A selection stays open even if the filters would now hide it. */
  protected readonly selected = computed<CategorisedOverflow | undefined>(() => {
    const overflow = this.all().find((o) => o.id === this.selectedId());
    return overflow && { overflow, category: categorise(overflow, this.generatedAt()) };
  });

  constructor() {
    // Keep the address bar in step so that a particular overflow can be linked to.
    effect(() => {
      const url = new URL(this.window.location.href);
      const id = this.selectedId();
      if (id) {
        url.searchParams.set('overflow', id);
      } else {
        url.searchParams.delete('overflow');
      }
      this.window.history.replaceState(null, '', url);
    });
  }

  protected update(change: Partial<Filters>): void {
    this.filters.update((filters) => ({ ...filters, ...change }));
  }

  protected toggle(category: Category): void {
    const categories = new Set(this.filters().categories);
    if (!categories.delete(category)) {
      categories.add(category);
    }
    this.update({ categories });
  }

  protected reset(): void {
    this.filters.set(noFilters());
  }

  private shiftDays(from: string, days: number): string {
    if (!from) {
      return '';
    }
    const date = new Date(from);
    date.setUTCDate(date.getUTCDate() + days);
    return date.toISOString().slice(0, 10);
  }
}
