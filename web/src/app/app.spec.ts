import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { HISTORY, MODEL, OVERFLOWS, RAIN, STATUS } from '../testing/fixtures';
import { App } from './app';

/** The test environment has no canvas, so the map is given one that ignores every drawing call. */
function fakeCanvas(): void {
  const context = new Proxy({}, { get: () => () => undefined });
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(
    context as CanvasRenderingContext2D,
  );
}

describe('App', () => {
  let fixture: ComponentFixture<App>;
  let http: HttpTestingController;
  let page: HTMLElement;

  beforeEach(() => {
    fakeCanvas();
    window.history.replaceState(null, '', '/');
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
  });

  afterEach(async () => {
    // Leaflet redraws on the next frame. Let that happen while the map still exists.
    await new Promise((resolve) => requestAnimationFrame(resolve));
    vi.restoreAllMocks();
  });

  // Not whenStable(), which would wait for requests that a test has deliberately left unanswered.
  const settle = async () => {
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
  };

  async function start(address = '/'): Promise<void> {
    window.history.replaceState(null, '', address);
    fixture = TestBed.createComponent(App);
    http = TestBed.inject(HttpTestingController);
    page = fixture.nativeElement;
    fixture.detectChanges();
  }

  async function load(): Promise<void> {
    http.expectOne('data/overflows.json').flush(OVERFLOWS);
    http.expectOne('data/status.json').flush(STATUS);
    http.expectOne('data/model.json').flush(MODEL);
    await settle();
  }

  const listed = () => [...page.querySelectorAll('li strong')].map((e) => e.textContent?.trim());

  async function choose(selector: string, value: string, event = 'change'): Promise<void> {
    const control = page.querySelector<HTMLInputElement>(selector)!;
    control.value = value;
    control.dispatchEvent(new Event(event));
    await settle();
  }

  it('shows a loading message, then the overflows with counts', async () => {
    await start();
    expect(page.textContent).toContain('Loading overflows');

    await load();

    expect(listed()).toEqual(['River Alpha', 'River Beta', 'River Gamma', 'TEST OFFLINE CSO']);
    expect(page.textContent).toContain('Spilling at last update (1)');
    expect(page.textContent).toContain('Last updated');
  });

  it('warns that old data is out of date', async () => {
    await start();
    await load();

    expect(page.querySelector('.warning')?.textContent).toContain('out of date');
  });

  it('filters by company, river, date and status, and clears', async () => {
    await start();
    await load();

    await choose('select', 'Other Water');
    expect(listed()).toEqual(['River Beta']);
    await choose('select', '');

    await choose('input[type=search]', 'gamma', 'input');
    expect(listed()).toEqual(['River Gamma']);
    await choose('input[type=search]', '', 'input');

    await choose('input[type=date]', '2026-03-05');
    expect(listed()).toEqual(['River Alpha', 'River Beta']);

    page.querySelector<HTMLInputElement>('input[type=checkbox]')!.click();
    await settle();
    expect(listed()).toEqual(['River Beta']);

    [...page.querySelectorAll('button')].find((b) => b.textContent?.includes('Clear'))!.click();
    await settle();
    expect(listed()).toHaveLength(4);
  });

  it('narrows the list to those at higher risk', async () => {
    await start();
    await load();
    expect(page.textContent).toContain('Only higher risk in the next 24 hours (1)');

    [...page.querySelectorAll<HTMLInputElement>('input[type=checkbox]')].at(-1)!.click();
    await settle();

    expect(listed()).toEqual(['River Beta']);
    expect(page.textContent).toContain('Estimate 62%');
  });

  it('shows an estimate with its inputs and test results', async () => {
    await start('/?overflow=T2');
    await load();
    http.expectOne('data/spills/1.json').flush(HISTORY);
    await settle();
    http.expectOne('data/rain/ea-1.json').flush(RAIN);
    await settle();

    const text = page.textContent!.replace(/\s+/g, ' ');
    expect(text).toContain('62% chance of a spill in the next 24 hours');
    expect(text).toContain('Higher risk');
    expect(text).toContain('not a forecast or a warning');
    expect(text).toContain('10 h 0 min earlier');
    expect(text).toMatch(/This model ?50% ?40%/);
    expect(text).toContain('right 70% of the time');
    expect(text).toMatch(/60 to 70% ?50%/);
  });

  it('works without a model', async () => {
    await start('/?overflow=T2');
    http.expectOne('data/overflows.json').flush(OVERFLOWS);
    http.expectOne('data/status.json').flush(STATUS);
    http.expectOne('data/model.json').flush('', { status: 404, statusText: 'Not Found' });
    await settle();

    expect(page.querySelector('#risk-title')).toBeNull();
    expect(page.textContent).not.toContain('higher risk');
  });

  it('offers a retry when the data cannot be loaded', async () => {
    await start();
    http.expectOne('data/overflows.json').flush('', { status: 500, statusText: 'Server Error' });
    await settle();
    expect(page.querySelector('[role=alert]')?.textContent).toContain('could not be loaded');

    page.querySelector<HTMLButtonElement>('[role=alert] button')!.click();
    fixture.detectChanges();

    http.expectOne('data/overflows.json');
  });

  it('keeps the chosen overflow in the address', async () => {
    await start();
    await load();

    page.querySelector<HTMLButtonElement>('li button')!.click();
    await settle();

    expect(window.location.search).toBe('?overflow=T1');
  });
});

describe('App with a linked overflow', () => {
  beforeEach(() => {
    fakeCanvas();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
  });

  afterEach(async () => {
    // Leaflet redraws on the next frame. Let that happen while the map still exists.
    await new Promise((resolve) => requestAnimationFrame(resolve));
    vi.restoreAllMocks();
  });

  it('opens its history, chart and rainfall', async () => {
    window.history.replaceState(null, '', '/?overflow=T1');
    const fixture = TestBed.createComponent(App);
    const http = TestBed.inject(HttpTestingController);
    const page: HTMLElement = fixture.nativeElement;
    const settle = async () => {
      fixture.detectChanges();
      await new Promise((resolve) => setTimeout(resolve));
      fixture.detectChanges();
    };

    fixture.detectChanges();
    http.expectOne('data/overflows.json').flush(OVERFLOWS);
    http.expectOne('data/status.json').flush(STATUS);
    http.expectOne('data/model.json').flush(MODEL);
    await settle();
    http.expectOne('data/spills/1.json').flush(HISTORY);
    await settle();
    http.expectOne('data/rain/ea-1.json').flush(RAIN);
    await settle();

    expect(page.querySelector('h2')?.textContent).toContain('River Alpha');
    expect(page.querySelectorAll('app-history-chart rect.bar').length).toBeGreaterThan(0);
    expect(page.textContent).toContain('Still going');
    expect(page.textContent).toContain('collecting since');

    const select = page.querySelector<HTMLSelectElement>('.gauge select')!;
    select.value = 'ea-2';
    select.dispatchEvent(new Event('change'));
    await settle();
    http.expectOne('data/rain/ea-2.json').flush('', { status: 404, statusText: 'Not Found' });
    await settle();
    expect(page.textContent).toContain('No rainfall is available');

    [...page.querySelectorAll('button')].find((b) => b.textContent?.includes('90 days'))!.click();
    await settle();
    expect(page.textContent).toContain('mm per day');
    expect(page.textContent).toContain('Estimated from when');
    expect(page.textContent).toContain('Longer than a week');

    page.querySelector<HTMLButtonElement>('.back')!.click();
    await settle();
    expect(page.querySelector('app-detail-panel')).toBeNull();
  });
});
