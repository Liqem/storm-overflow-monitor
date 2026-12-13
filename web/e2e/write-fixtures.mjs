// Puts the made-up test data beside the built app, so that Lighthouse has a page to audit.
import { mkdirSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { HISTORY, MODEL, OVERFLOWS, RAIN, STATUS } from '../src/testing/fixtures.ts';

const data = fileURLToPath(new URL('../dist/web/browser/data/', import.meta.url));
const files = {
  'overflows.json': OVERFLOWS,
  'status.json': STATUS,
  'model.json': MODEL,
  'spills/1.json': HISTORY,
  'rain/ea-1.json': RAIN,
};

for (const [name, content] of Object.entries(files)) {
  mkdirSync(new URL('.', `file:///${data}${name}`), { recursive: true });
  writeFileSync(data + name, JSON.stringify(content));
}
