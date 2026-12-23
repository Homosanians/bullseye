import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import { expect, test } from 'vitest';

/*
 * Never "·" as a separator in UI text ("let's never use them"). The whole app says
 * nothing with a middle dot: a comma, a muted second span, or a label and its value instead.
 * Comments may still use one (a product in a formula, an old string named as a Don't). Tests and
 * generated files are not scanned.
 */

const ROOT = __dirname;

/**
 * The design system page's Don'ts: the wrong version drawn on purpose beside the right one
 * (README rule 19). Only these exact strings, on that page, may hold a middle dot.
 */
const DONTS: Readonly<Record<string, readonly string[]>> = {
  'designSystem/DesignSystemPage.tsx': [
    'Normal · Pushes · 0 today',
    'Move up · Move down',
    'Person · Bullseye detections',
    'Why is this here? Gate: Gate · person · its zone',
    '◉ Priority · On. · Normal | Urgent · Remove the rule',
    'Added 31/10/2026, 00:21 · Last sent 07/11/2026, 17:54 · Not getting through',
    'Mode · Away',
  ],
  'designSystem/ModeButtonSpecimen.tsx': ['Mode · Away', 'Home · Away · Night'],
  'designSystem/TurnedEventSpecimen.tsx': ['Person · Walkway'],
  'designSystem/HealthProblemsSpecimen.tsx': ['For 1 h 37 min · 1 h 28 min lost'],
  'designSystem/HealthStripSpecimen.tsx': ['96.9% · 45 min lost'],
  'designSystem/LowQualitySpecimen.tsx': ['Low quality only · main lost'],
  'designSystem/UpdatesSpecimen.tsx': ['Rolled back · yesterday'],
  'modules/faces/specimens.tsx': [
    'face crops + body · 47%',
    'First 11/24/2026 · last 11/26/2026, Gate',
  ],
  'modules/plates/specimens.tsx': ['Dune · x 0.76, y 0.02, w 0.20, h 0.05'],
};

/** Files not scanned: none since the delivery settings rewrote Settings › Notifications' device rows. */
const EXEMPT: readonly string[] = [];

/** eventReads.lint.test.ts's probes: they come and go while that test runs beside this one, and hold no screen. */
const PROBES = '__eventGuardProbes__';

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    if (name === PROBES) return [];
    const full = join(dir, name);
    return statSync(full).isDirectory() ? sources(full) : [full];
  });
}

function pathOf(file: string): string {
  return relative(ROOT, file).split(sep).join('/');
}

function scanned(file: string): boolean {
  const path = pathOf(file);
  if (!/\.(ts|tsx)$/.test(path)) return false;
  if (/\.test\.tsx?$/.test(path) || path.endsWith('.d.ts')) return false;
  if (path.startsWith('test/') || path.includes('/generated/')) return false;
  return !EXEMPT.includes(path);
}

/** The line without the page's own Don'ts, which keep their dots on purpose. */
function withoutDonts(path: string, line: string): string {
  return (DONTS[path] ?? []).reduce((rest, dont) => rest.split(dont).join(''), line);
}

function code(text: string): string {
  // Comments out: block comments, then line comments that start a line or follow code.
  return text.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/.*$/gm, '$1');
}

test('no screen draws a middle-dot separator', () => {
  const found = sources(ROOT)
    .filter(scanned)
    .flatMap((file) =>
      code(readFileSync(file, 'utf8'))
        .split('\n')
        .filter((line) => /·|\\u00b7|&middot;/i.test(withoutDonts(pathOf(file), line)))
        .map((line) => `${pathOf(file)}: ${line.trim()}`),
    );
  expect(found).toEqual([]);
});

test('each Don’t the scan lets through is still on the page, so the list cannot go stale', () => {
  for (const [path, donts] of Object.entries(DONTS)) {
    const text = readFileSync(join(ROOT, path), 'utf8');
    for (const dont of donts) expect(text).toContain(dont);
  }
});
