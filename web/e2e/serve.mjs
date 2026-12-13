// Serves the production build under the same path as GitHub Pages, for browser tests and Lighthouse.
import { createReadStream, existsSync, statSync } from 'node:fs';
import { createServer } from 'node:http';
import { extname, join, normalize, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createGzip } from 'node:zlib';

const root = fileURLToPath(new URL('../dist/web/browser', import.meta.url));
const base = '/storm-overflow-monitor/';
const port = Number(process.env.E2E_PORT ?? 4173);
const types = {
  '.css': 'text/css',
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript',
  '.json': 'application/json',
  '.svg': 'image/svg+xml',
};

createServer((request, response) => {
  const { pathname } = new URL(request.url, 'http://localhost');
  const relative = pathname.startsWith(base) ? pathname.slice(base.length) : null;
  const file = relative === null ? null : normalize(join(root, relative || 'index.html'));

  if (!file?.startsWith(root + sep) || !existsSync(file) || !statSync(file).isFile()) {
    response.writeHead(404).end();
    return;
  }

  response.writeHead(200, {
    'Content-Type': types[extname(file)] ?? 'application/octet-stream',
    'Content-Encoding': 'gzip',
  });
  createReadStream(file).pipe(createGzip()).pipe(response);
}).listen(port, 'localhost');
