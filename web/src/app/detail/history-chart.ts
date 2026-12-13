import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { RainBar, SpillBand, TimeWindow, axisMaximum, barSize } from '../core/chart';
import { formatDateTime, formatDay } from '../core/format';

const WIDTH = 600;
const HEIGHT = 220;
const LEFT = 36;
const RIGHT = 8;
const TOP = 26;
const BOTTOM = 24;
const PLOT_WIDTH = WIDTH - LEFT - RIGHT;
const PLOT_HEIGHT = HEIGHT - TOP - BOTTOM;

/** Rainfall bars with the spills shaded behind them, on a shared time axis. */
@Component({
  selector: 'app-history-chart',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <p class="legend">
      <span><i class="rain"></i>Rainfall (mm per {{ unit() }})</span>
      <span><i class="spill"></i>Spilling</span>
      <span><i class="none"></i>No rain reading</span>
    </p>
    <svg [attr.viewBox]="viewBox" role="img" [attr.aria-label]="summary()">
      @for (band of bands(); track $index) {
        <rect
          class="band"
          [attr.x]="x(band.start)"
          [attr.y]="top"
          [attr.width]="width(band)"
          [attr.height]="plotHeight"
        />
        <rect
          class="strip"
          [attr.x]="x(band.start)"
          [attr.y]="6"
          [attr.width]="width(band)"
          height="12"
        />
      }
      @for (tick of yTicks(); track tick) {
        <line
          class="grid"
          [attr.x1]="left"
          [attr.x2]="left + plotWidth"
          [attr.y1]="y(tick)"
          [attr.y2]="y(tick)"
        />
        <text class="y" [attr.x]="left - 4" [attr.y]="y(tick) + 4">{{ tick }}</text>
      }
      @for (bar of bars(); track bar.start) {
        @if (bar.millimetres === null) {
          <rect
            class="gap"
            [attr.x]="x(bar.start)"
            [attr.y]="top + plotHeight - 3"
            [attr.width]="barWidth(bar)"
            height="3"
          />
        } @else if (bar.millimetres > 0) {
          <rect
            class="bar"
            [attr.x]="x(bar.start)"
            [attr.y]="y(bar.millimetres)"
            [attr.width]="barWidth(bar)"
            [attr.height]="top + plotHeight - y(bar.millimetres)"
          />
        }
        <rect
          class="hit"
          [attr.x]="x(bar.start)"
          [attr.y]="top"
          [attr.width]="barWidth(bar)"
          [attr.height]="plotHeight"
          (pointerenter)="hovered.set(bar)"
          (pointerdown)="hovered.set(bar)"
        />
      }
      @for (tick of xTicks(); track tick.at) {
        <text class="x" [attr.x]="x(tick.at)" [attr.y]="height - 6">{{ tick.label }}</text>
      }
    </svg>
    <p class="readout">{{ readout() }}</p>
  `,
  styles: `
    svg {
      display: block;
      width: 100%;
      height: auto;
    }
    .band {
      fill: #c62828;
      opacity: 0.14;
    }
    .strip {
      fill: #c62828;
    }
    .bar {
      fill: #1d5fae;
    }
    .gap {
      fill: #9aa0a6;
    }
    .hit {
      fill: transparent;
    }
    .grid {
      stroke: #dadce0;
      stroke-width: 1;
    }
    text {
      fill: #44474a;
      font-size: 12px;
    }
    .y {
      text-anchor: end;
    }
    .x {
      text-anchor: middle;
    }
    .legend {
      display: flex;
      flex-wrap: wrap;
      gap: 1rem;
      margin: 0 0 0.25rem;
      font-size: 0.85rem;
    }
    .legend i {
      display: inline-block;
      width: 0.8em;
      height: 0.8em;
      margin-right: 0.35em;
    }
    .legend .rain {
      background: #1d5fae;
    }
    .legend .spill {
      background: #c62828;
    }
    .legend .none {
      background: #9aa0a6;
      height: 0.25em;
      vertical-align: middle;
    }
    .readout {
      min-height: 1.4em;
      margin: 0.25rem 0 0;
      font-size: 0.85rem;
    }
  `,
})
export class HistoryChart {
  readonly bars = input.required<RainBar[]>();
  readonly bands = input.required<SpillBand[]>();
  readonly window = input.required<TimeWindow>();

  protected readonly viewBox = `0 0 ${WIDTH} ${HEIGHT}`;
  protected readonly left = LEFT;
  protected readonly top = TOP;
  protected readonly height = HEIGHT;
  protected readonly plotWidth = PLOT_WIDTH;
  protected readonly plotHeight = PLOT_HEIGHT;
  protected readonly hovered = signal<RainBar | null>(null);

  protected readonly unit = computed(() => (barSize(this.window()) > 3_600_000 ? 'day' : 'hour'));
  private readonly maximum = computed(() => axisMaximum(this.bars()));
  protected readonly yTicks = computed(() => [0, this.maximum() / 2, this.maximum()]);

  protected readonly xTicks = computed(() => {
    const { from, to } = this.window();
    return [0.08, 0.36, 0.64, 0.92].map((share) => {
      const at = from + share * (to - from);
      return { at, label: formatDay(at) };
    });
  });

  protected readonly summary = computed(() => {
    const total = this.bars().reduce((sum, bar) => sum + (bar.millimetres ?? 0), 0);
    return `Chart of rainfall and spills. ${total.toFixed(1)} mm of rain and ${this.bands().length} spills in the period shown. The same figures are listed below.`;
  });

  protected readonly readout = computed(() => {
    const bar = this.hovered();
    if (!bar) {
      return 'Point at or tap a bar for its value.';
    }

    const value = bar.millimetres === null ? 'no reading' : `${bar.millimetres.toFixed(1)} mm`;
    const when = this.unit() === 'day' ? formatDay(bar.start) : formatDateTime(bar.start);
    return `${when}: ${value}`;
  });

  protected x(time: number): number {
    const { from, to } = this.window();
    const share = (Math.min(Math.max(time, from), to) - from) / (to - from);
    return LEFT + share * PLOT_WIDTH;
  }

  protected y(millimetres: number): number {
    return TOP + PLOT_HEIGHT * (1 - millimetres / this.maximum());
  }

  /** Short spills are widened to stay visible. */
  protected width(band: SpillBand): number {
    return Math.max(2, this.x(band.end) - this.x(band.start));
  }

  protected barWidth(bar: RainBar): number {
    return Math.max(1, this.x(bar.end) - this.x(bar.start) - 1);
  }
}
