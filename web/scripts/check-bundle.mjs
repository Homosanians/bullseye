// Fails when the production bundle in dist/ contains development-only code:
// the in-memory API mock, its live socket or the component gallery. Run it after `npm run build`.
import { readFileSync, readdirSync } from 'node:fs';
import { join, resolve } from 'node:path';

const root = resolve(import.meta.dirname, '..');

// A string that survives minification, and the source file it is taken from.
const markers = [
  { text: 'sim-camera-1', source: 'src/api/mockConstants.ts', what: 'the API mock' },
  { text: 'sim-admin-1', source: 'src/api/mockConstants.ts', what: 'the API mock' },
  { text: 'found-barn', source: 'src/api/mock.ts', what: 'the API mock' },
  { text: 'sim-live-socket-1', source: 'src/video/mockLive.ts', what: 'the mocked live socket' },
  { text: 'Match confidence', source: 'src/screens/Gallery.tsx', what: 'the component gallery' },
];

const problems = [];

// A marker that is no longer in its source would let the check pass for the wrong reason.
for (const marker of markers) {
  if (!readFileSync(join(root, marker.source), 'utf8').includes(marker.text)) {
    problems.push(`"${marker.text}" is not in ${marker.source} any more: update this script`);
  }
}

function filesUnder(directory) {
  return readdirSync(directory, { withFileTypes: true }).flatMap((entry) =>
    entry.isDirectory() ? filesUnder(join(directory, entry.name)) : [join(directory, entry.name)],
  );
}

const files = filesUnder(join(root, 'dist')).filter((file) => /\.(js|css|html)$/.test(file));
if (files.length === 0) problems.push('dist/ has no bundle: run `npm run build` first');

for (const file of files) {
  const content = readFileSync(file, 'utf8');
  for (const marker of markers) {
    if (content.includes(marker.text)) {
      problems.push(`${file} contains ${marker.what} ("${marker.text}")`);
    }
  }
}

if (problems.length > 0) {
  console.error(problems.join('\n'));
  process.exit(1);
}
console.log(`dist/ is clean: no mock and no gallery in ${files.length} files`);
