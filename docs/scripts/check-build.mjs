// Fails when the site is not whole. A build can end with exit code 0 halfway: when Pagefind's program dies, Astro stops
// without an error, and the links are never checked. The sitemap is written last, after the links, so it proves the rest.
import { existsSync } from 'node:fs';
import { join, resolve } from 'node:path';

const dist = resolve(process.argv[2] ?? join(import.meta.dirname, '..', 'dist'));
const missing = ['index.html', 'pagefind/pagefind.js', 'sitemap-index.xml'].filter((file) => !existsSync(join(dist, file)));

if (missing.length > 0) {
  console.error(`The build stopped before the end: ${dist} has no ${missing.join(', ')}.`);
  process.exit(1);
}
