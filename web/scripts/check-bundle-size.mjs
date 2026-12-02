// Fails when the production bundle grows past its budget: what the first load of the page
// downloads (the entry script, the scripts it preloads and its style sheet), or any one chunk
// loaded later. Sizes are gzip, as a phone downloads them. Run it after `npm run build`;
// `node scripts/check-bundle-size.mjs <dist>` checks another build.
//
// The budgets sit a little above the sizes of the build that split the screens by route
// (perf/route-code-splitting, 2026-12-02). A change that crosses one either moves code out of the
// first load (a screen or a feature imported where it is used, `screens/areas.ts`) or raises the
// budget here, with the reason in its commit.
import { readFileSync, readdirSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { gzipSync } from 'node:zlib';

const KB = 1024;
const budgets = {
  /** The entry script and the chunks index.html preloads with it, together. */
  firstLoadJs: 450 * KB,
  /** The style sheets index.html links, together. */
  firstLoadCss: 64 * KB,
  /** Any other script or style sheet, each on its own: a screen, a panel, a worker. */
  chunk: 64 * KB,
};

const dist = resolve(process.argv[2] ?? join(import.meta.dirname, '..', 'dist'));

function filesUnder(directory) {
  return readdirSync(directory, { withFileTypes: true }).flatMap((entry) =>
    entry.isDirectory() ? filesUnder(join(directory, entry.name)) : [join(directory, entry.name)],
  );
}

const gzipped = (file) => gzipSync(readFileSync(file), { level: 9 }).length;
const kb = (bytes) => `${(bytes / KB).toFixed(1)} kB`;

const html = readFileSync(join(dist, 'index.html'), 'utf8');
const linked = (pattern) => [...html.matchAll(pattern)].map((match) => join(dist, match[1]));
const firstJs = [
  ...linked(/<script[^>]*type="module"[^>]*src="([^"]+)"/g),
  ...linked(/<link[^>]*rel="modulepreload"[^>]*href="([^"]+)"/g),
];
const firstCss = linked(/<link[^>]*rel="stylesheet"[^>]*href="([^"]+)"/g);

const problems = [];
if (firstJs.length === 0) problems.push(`${dist}/index.html loads no module script: build first`);

function check(what, bytes, budget) {
  const line = `${what}: ${kb(bytes)} gzip (budget ${kb(budget)})`;
  console.log(line);
  if (bytes > budget) problems.push(`${line} is over by ${kb(bytes - budget)}`);
}

const total = (files) => files.reduce((sum, file) => sum + gzipped(file), 0);
check(`First load, ${String(firstJs.length)} script(s)`, total(firstJs), budgets.firstLoadJs);
check(
  `First load, ${String(firstCss.length)} style sheet(s)`,
  total(firstCss),
  budgets.firstLoadCss,
);

// Fonts, the speech model and its WebAssembly are files a feature fetches, not chunks of the app.
const first = new Set([...firstJs, ...firstCss]);
const later = filesUnder(dist)
  .filter((file) => /\.(js|css)$/.test(file) && !first.has(file))
  .map((file) => ({ file, bytes: gzipped(file) }))
  .sort((a, b) => b.bytes - a.bytes);
const largest = later[0];
if (largest !== undefined) {
  console.log(
    `${String(later.length)} later chunks, the largest ${largest.file.slice(dist.length + 1)}: ${kb(largest.bytes)} gzip (budget ${kb(budgets.chunk)})`,
  );
}
const all = total([...first]) + later.reduce((sum, { bytes }) => sum + bytes, 0);
console.log(`Every script and style sheet together: ${kb(all)} gzip (no budget)`);
for (const { file, bytes } of later) {
  if (bytes > budgets.chunk) {
    check(`Chunk ${file.slice(dist.length + 1)}`, bytes, budgets.chunk);
  }
}

if (problems.length > 0) {
  console.error(
    `\nThe bundle is over its budget (scripts/check-bundle-size.mjs):\n${problems.join('\n')}`,
  );
  process.exit(1);
}
console.log('The bundle is within its budget.');
