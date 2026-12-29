import { Page, expect, test } from '@playwright/test';
import { HISTORY, MODEL, OVERFLOWS, RAIN, STATUS } from '../src/testing/fixtures';

const BLANK_TILE = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==',
  'base64',
);

/** Serves made-up data and blank map tiles, so the tests depend on nothing outside this machine. */
async function stub(page: Page): Promise<void> {
  const files: Record<string, unknown> = {
    'overflows.json': OVERFLOWS,
    'status.json': STATUS,
    'model.json': MODEL,
    'spills/1.json': HISTORY,
    'rain/ea-1.json': RAIN,
  };

  await page.route('https://tile.openstreetmap.org/**', (route) =>
    route.fulfill({ contentType: 'image/png', body: BLANK_TILE }),
  );
  await page.route('**/data/**', (route) => {
    const name = route.request().url().split('/data/')[1];
    return name in files ? route.fulfill({ json: files[name] }) : route.fulfill({ status: 404 });
  });
}

const results = (page: Page) => page.locator('section li strong');

test.beforeEach(async ({ page }) => stub(page));

test('loads the map with a marker for each located overflow', async ({ page }) => {
  await page.goto('./');

  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Storm Overflow Monitor');
  await expect(page.locator('.leaflet-container canvas')).toBeVisible();
  await expect(page.getByRole('region', { name: /Map of storm overflows/ })).toBeVisible();
  await expect(results(page)).toHaveCount(4);
  await expect(page.locator('header time')).toBeVisible();
  await expect(page.getByText('This data is out of date')).toBeVisible();
});

test('opens an overflow and shows its history and rainfall', async ({ page }) => {
  await page.goto('./');

  await page.getByRole('button', { name: /River Alpha/ }).click();

  await expect(page.getByRole('heading', { level: 2, name: 'River Alpha' })).toBeFocused();
  await expect(page.getByRole('img', { name: /Chart of rainfall and spills/ })).toBeVisible();
  await expect(page.getByRole('cell', { name: 'Still going' })).toBeVisible();
  await expect(page).toHaveURL(/overflow=T1/);

  await page.getByRole('button', { name: 'Back to list' }).click();
  await expect(results(page)).toHaveCount(4);
});

test('filters by company, river, date and status', async ({ page, isMobile }) => {
  await page.goto('./');
  if (isMobile) {
    await page.getByRole('button', { name: /Filter by company/ }).click();
  }

  await page.getByLabel('Water company').selectOption('Other Water');
  await expect(results(page)).toHaveText(['River Beta']);
  await page.getByRole('button', { name: 'Clear filters' }).click();

  await page.getByLabel('River or water').fill('gamma');
  await expect(results(page)).toHaveText(['River Gamma']);
  await page.getByRole('button', { name: 'Clear filters' }).click();

  await page.getByLabel('Spilled from').fill('2026-03-05');
  await expect(results(page)).toHaveText(['River Alpha', 'River Beta']);

  await page.getByRole('checkbox', { name: /Spilling at last update/ }).uncheck();
  await expect(results(page)).toHaveText(['River Beta']);
});

test('flags overflows at higher risk and explains the estimate', async ({ page }) => {
  await page.goto('./');

  await page.getByRole('checkbox', { name: /Only higher risk/ }).check();
  await expect(results(page)).toHaveText(['River Beta']);
  await page.getByRole('button', { name: /River Beta/ }).click();

  await expect(page.getByRole('heading', { name: 'Spill risk estimate' })).toBeVisible();
  await expect(page.getByText('not a forecast or a warning')).toBeVisible();
  await page.getByText('How accurate is it?').click();
  await expect(page.getByRole('row', { name: /This model/ })).toContainText('50%');
});

test('opens the overflow named in a shared link', async ({ page }) => {
  await page.goto('./?overflow=T1');

  await expect(page.getByRole('heading', { level: 2, name: 'River Alpha' })).toBeVisible();
});

test('says so when the data cannot be loaded', async ({ page }) => {
  await page.route('**/data/overflows.json', (route) => route.fulfill({ status: 500 }));

  await page.goto('./');

  await expect(page.getByRole('alert')).toContainText('could not be loaded');
  await expect(page.getByRole('button', { name: 'Try again' })).toBeVisible();
});

test('does not scroll sideways', async ({ page }) => {
  await page.goto('./?overflow=T1');
  await expect(page.getByRole('img', { name: /Chart of rainfall/ })).toBeVisible();

  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - window.innerWidth,
  );

  expect(overflow).toBeLessThanOrEqual(0);
});
