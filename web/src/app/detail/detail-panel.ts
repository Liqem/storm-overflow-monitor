import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { rainBars, spillBands } from '../core/chart';
import { DataService } from '../core/data.service';
import { formatDateTime, formatDay, formatDuration } from '../core/format';
import { STALE_AFTER_MS } from '../core/freshness';
import { CategorisedOverflow } from '../core/filters';
import { styleOf, titleOf } from '../core/status';
import { HistoryChart } from './history-chart';

const HOUR_MS = 60 * 60 * 1000;
const LONG_SPILL_MS = 7 * 24 * HOUR_MS;

@Component({
  selector: 'app-detail-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HistoryChart],
  templateUrl: './detail-panel.html',
  styleUrl: './detail-panel.css',
})
export class DetailPanel {
  private readonly data = inject(DataService);

  readonly selected = input.required<CategorisedOverflow>();
  readonly asOf = input.required<string>();
  readonly collectingSince = input<string>();
  /** The map's date filter, which the history follows when set. */
  readonly from = input('');
  readonly to = input('');
  readonly closed = output<void>();

  protected readonly ranges = [
    { hours: 48, label: '48 hours' },
    { hours: 7 * 24, label: '7 days' },
    { hours: 30 * 24, label: '30 days' },
    { hours: 90 * 24, label: '90 days' },
  ];
  protected readonly rangeHours = signal(7 * 24);
  private readonly chosenGauge = signal<string | null>(null);
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');

  protected readonly overflow = computed(() => this.selected().overflow);
  protected readonly title = computed(() => titleOf(this.overflow()));
  private readonly overflowId = computed(() => this.overflow().id);
  protected readonly style = computed(() => styleOf(this.selected().category));

  protected readonly history = rxResource({
    params: () => ({ bucket: this.overflow().bucket, id: this.overflow().id }),
    stream: ({ params }) => this.data.history(params.bucket, params.id),
  });

  protected readonly gauges = computed(() =>
    this.history.hasValue() ? this.history.value().gauges : [],
  );
  protected readonly gaugeId = computed(() => {
    const chosen = this.chosenGauge();
    const gauges = this.gauges();
    return gauges.some((g) => g.id === chosen) ? chosen! : gauges[0]?.id;
  });

  protected readonly rain = rxResource({
    params: () => this.gaugeId(),
    stream: ({ params }) => this.data.rain(params),
  });

  protected readonly filtered = computed(() => !!(this.from() || this.to()));

  protected readonly window = computed(() => {
    const now = Date.parse(this.asOf());
    if (!this.filtered()) {
      return { from: now - this.rangeHours() * HOUR_MS, to: now };
    }

    const to = this.to() ? Math.min(Date.parse(this.to()) + 24 * HOUR_MS, now) : now;
    const from = this.from() ? Date.parse(this.from()) : to - 90 * 24 * HOUR_MS;
    return { from: Math.min(from, to - HOUR_MS), to };
  });

  private readonly spills = computed(() =>
    this.history.hasValue() ? this.history.value().spills : [],
  );
  protected readonly bands = computed(() => spillBands(this.spills(), this.window()));
  protected readonly bars = computed(() =>
    rainBars(this.rain.hasValue() ? this.rain.value() : undefined, this.window()),
  );
  protected readonly wetPeriods = computed(() =>
    this.bars()
      .filter((bar) => (bar.millimetres ?? 0) > 0)
      .reverse(),
  );

  /** Newest first, limited to the period on the chart. */
  protected readonly rows = computed(() => {
    const { from, to } = this.window();
    const now = Date.parse(this.asOf());
    return this.spills()
      .filter((s) => Date.parse(s.start) < to && (s.end ? Date.parse(s.end) : now) > from)
      .map((spill) => {
        const duration = (spill.end ? Date.parse(spill.end) : now) - Date.parse(spill.start);
        return { spill, duration, long: duration > LONG_SPILL_MS };
      })
      .reverse();
  });

  protected readonly anyEstimated = computed(() =>
    this.rows().some((r) => r.spill.startEstimated || r.spill.endEstimated),
  );
  protected readonly anyLong = computed(() => this.rows().some((r) => r.long));

  protected readonly missingFromFeed = computed(
    () => Date.parse(this.asOf()) - Date.parse(this.overflow().lastSeen) > STALE_AFTER_MS,
  );

  protected readonly formatDateTime = formatDateTime;
  protected readonly formatDay = formatDay;
  protected readonly formatDuration = formatDuration;

  constructor() {
    // Move keyboard and screen reader users to the panel when a different overflow is opened.
    effect(() => {
      if (this.overflowId()) {
        // Focusing also scrolls to the panel on phones, where it sits below the map.
        this.heading().nativeElement.focus();
      }
    });
  }

  protected chooseGauge(id: string): void {
    this.chosenGauge.set(id);
  }
}
