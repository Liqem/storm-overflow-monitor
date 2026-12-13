import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  effect,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import * as L from 'leaflet';
import { CategorisedOverflow, byImportance, isFlagged } from '../core/filters';
import { styleOf, titleOf } from '../core/status';

/** Matches the ring in the key. */
const FLAG_COLOUR = '#6a1b9a';

@Component({
  selector: 'app-overflow-map',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<div
    #container
    class="map"
    role="region"
    aria-label="Map of storm overflows. The list beside the map offers the same overflows."
  ></div>`,
  styles: `
    :host,
    .map {
      display: block;
      height: 100%;
      width: 100%;
    }
  `,
})
export class OverflowMap {
  readonly overflows = input.required<CategorisedOverflow[]>();
  readonly selectedId = input<string | null>(null);
  /** Estimates at or above this get a ring. */
  readonly threshold = input<number>();
  readonly picked = output<string>();

  private readonly container = viewChild.required<ElementRef<HTMLElement>>('container');
  private readonly map = signal<L.Map | null>(null);
  private readonly markers = L.layerGroup();
  private highlight?: L.CircleMarker;
  private shownSelection: string | null = null;

  constructor() {
    afterNextRender(() => this.create());
    effect(() => this.draw(this.overflows(), this.threshold()));
    effect(() => this.showSelection(this.selectedId()));
    inject(DestroyRef).onDestroy(() => this.map()?.remove());
  }

  private create(): void {
    // A canvas renderer copes with many thousands of markers, where one element each would not.
    const map = L.map(this.container().nativeElement, { preferCanvas: true, zoomSnap: 0.25 });
    // Fit Great Britain whatever the shape of the screen.
    map.fitBounds([
      [50, -6],
      [58.7, 1.8],
    ]);
    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
      maxZoom: 18,
      attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a>',
    }).addTo(map);
    this.markers.addTo(map);
    this.map.set(map);
  }

  private draw(overflows: CategorisedOverflow[], threshold: number | undefined): void {
    if (!this.map()) {
      return;
    }

    this.markers.clearLayers();
    // Draw the least important first so that live spills end up on top.
    for (const { overflow, category } of [...overflows].sort(byImportance).reverse()) {
      if (overflow.lat === undefined || overflow.lon === undefined) {
        continue;
      }

      const style = styleOf(category);
      const flagged = isFlagged(overflow, threshold);
      L.circleMarker([overflow.lat, overflow.lon], {
        radius: flagged ? style.radius + 2 : style.radius,
        color: flagged ? FLAG_COLOUR : style.hollow ? style.colour : '#ffffff',
        weight: flagged ? 3 : style.hollow ? 2 : 1,
        fillColor: style.colour,
        fillOpacity: style.hollow ? 0 : 0.95,
      })
        .bindTooltip(
          `${titleOf(overflow)}: ${style.label}${flagged ? '. Higher risk of spilling next' : ''}`,
        )
        .on('click', () => this.picked.emit(overflow.id))
        .addTo(this.markers);
    }
  }

  private showSelection(id: string | null): void {
    const map = this.map();
    if (!map) {
      return;
    }

    this.highlight?.remove();
    const found = this.overflows().find((o) => o.overflow.id === id)?.overflow;
    if (found?.lat === undefined || found.lon === undefined) {
      return;
    }

    this.highlight = L.circleMarker([found.lat, found.lon], {
      radius: 13,
      color: '#111111',
      weight: 3,
      fill: false,
      interactive: false,
    }).addTo(map);

    // Only move the map when the choice changes, not when the filters do.
    if (this.shownSelection !== id) {
      this.shownSelection = id;
      map.setView([found.lat, found.lon], Math.max(map.getZoom(), 12));
    }
  }
}
