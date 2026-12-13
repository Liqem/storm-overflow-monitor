// Audits the built app with Lighthouse and fails unless accessibility scores 100.
// Run `npm run build:pages` first. Lighthouse is fetched on demand to keep it out of the dependencies.
// Lighthouse attaches to the headless browser that Playwright installs, so no Chrome is needed.
import { exec, execSync, spawn } from 'node:child_process';
import { mkdirSync, readFileSync } from 'node:fs';
import { promisify } from 'node:util';
import { chromium } from '@playwright/test';

const port = 4174;
const base = `http://localhost:${port}/storm-overflow-monitor/`;

execSync('node e2e/write-fixtures.mjs', { stdio: 'inherit' });
mkdirSync('test-results', { recursive: true });
const server = spawn('node', ['e2e/serve.mjs'], {
  stdio: 'inherit',
  env: { ...process.env, E2E_PORT: String(port) },
});

const debuggingPort = 9333;
const browser = await chromium.launch({ args: [`--remote-debugging-port=${debuggingPort}`] });
// Not execSync, which would block this process while it still owns the browser.
const run = promisify(exec);

let failed = false;
try {
  await new Promise((resolve) => setTimeout(resolve, 1000));

  // The list view and the detail panel are audited separately, for phones and for desktops.
  for (const [name, url, flags] of [
    ['list-mobile', base, ''],
    ['list-desktop', base, '--preset=desktop'],
    ['detail-mobile', `${base}?overflow=T1`, ''],
    ['detail-desktop', `${base}?overflow=T1`, '--preset=desktop'],
    ['estimate-mobile', `${base}?overflow=T2`, ''],
  ]) {
    const report = `test-results/lighthouse-${name}.json`;
    await run(
      `npx --yes lighthouse@13 "${url}" ${flags} --only-categories=accessibility --output=json ` +
        `--output-path=${report} --port=${debuggingPort} --quiet`,
    );

    const { categories, audits } = JSON.parse(readFileSync(report, 'utf8'));
    const score = Math.round(categories.accessibility.score * 100);
    console.log(`Lighthouse accessibility, ${name}: ${score}`);

    if (score < 100) {
      failed = true;
      for (const { id } of categories.accessibility.auditRefs) {
        const audit = audits[id];
        if (audit.score !== null && audit.score < 1) {
          console.log(`  ${id}: ${audit.title}`);
          for (const item of audit.details?.items ?? []) {
            console.log(`    ${item.node?.selector}: ${item.node?.explanation ?? ''}`);
          }
        }
      }
    }
  }
} finally {
  await browser.close();
  server.kill();
}

process.exit(failed ? 1 : 0);
