import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, test } from 'vitest';

// A checkout may convert line endings; the content must still be the same.
function read(path: string): string {
  return readFileSync(resolve(import.meta.dirname, path), 'utf8').replaceAll('\r\n', '\n');
}

test('src/styles/tokens.css is an unchanged copy of design-system/tokens.css', () => {
  const source = read('../../../design-system/tokens.css');
  const copy = read('./tokens.css');

  expect(source).toContain('--size-control: 32px');
  expect(copy, 'tokens drifted: run `npm run tokens:sync`').toBe(source);
});

function blockBody(css: string, opening: string): string {
  const open = css.indexOf('{', css.indexOf(opening));
  let depth = 0;
  for (let i = open; i < css.length; i++) {
    if (css[i] === '{') depth++;
    if (css[i] === '}' && --depth === 0) return css.slice(open + 1, i);
  }
  throw new Error(`unclosed block: ${opening}`);
}

function declaredNames(body: string): string[] {
  return [...body.matchAll(/(--[\w-]+)\s*:/g)].map((m) => m[1] ?? '');
}

function declaredValues(body: string): Record<string, string> {
  return Object.fromEntries(
    [...body.matchAll(/(--[\w-]+)\s*:\s*([^;]+);/g)].map((m) => [m[1] ?? '', (m[2] ?? '').trim()]),
  );
}

// The two dark blocks: the one that follows the system, and the one a person picks in the top bar.
const SYSTEM_DARK = '@media (prefers-color-scheme: dark)';
const EXPLICIT_DARK = ":root[data-theme='dark']";

test('the explicit dark block sets every token the system dark block sets, and no more', () => {
  const css = read('./tokens.css');
  const system = declaredNames(blockBody(css, SYSTEM_DARK));
  const explicit = declaredNames(blockBody(css, EXPLICIT_DARK));

  expect(system.length).toBeGreaterThan(30);
  expect([...new Set(explicit)].sort()).toEqual([...new Set(system)].sort());
  expect(declaredValues(blockBody(css, EXPLICIT_DARK))).toEqual(
    declaredValues(blockBody(css, SYSTEM_DARK)),
  );
});

test.each([
  ['system', SYSTEM_DARK],
  ['explicit', EXPLICIT_DARK],
])('the %s dark block sets no token twice', (_which, opening) => {
  const names = declaredNames(blockBody(read('./tokens.css'), opening));

  expect(names.filter((name, i) => names.indexOf(name) !== i)).toEqual([]);
});

function luminance(hex: string): number {
  const channel = (shift: number): number => {
    const c = ((parseInt(hex.slice(1), 16) >> shift) & 255) / 255;
    return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(16) + 0.7152 * channel(8) + 0.0722 * channel(0);
}

function contrast(a: string, b: string): number {
  const hi = Math.max(luminance(a), luminance(b));
  const lo = Math.min(luminance(a), luminance(b));
  return (hi + 0.05) / (lo + 0.05);
}

// Dark values as a person sees them: the base block with the dark block laid over it.
function darkTokens(opening: string): (name: string) => string {
  const css = read('./tokens.css');
  const merged = {
    ...declaredValues(blockBody(css, ':root {')),
    ...declaredValues(blockBody(css, opening)),
  };
  return (name) => {
    let value = merged[name] ?? '';
    for (let i = 0; i < 5 && value.startsWith('var('); i++)
      value = merged[value.slice(4, -1).trim()] ?? '';
    if (!value.startsWith('#')) throw new Error(`${name} is not a plain colour: ${value}`);
    return value;
  };
}

// The light theme is the base block alone (its 'opening' is the base block itself).
describe.each([
  ['light', ':root {'],
  ['system dark', SYSTEM_DARK],
  ['explicit dark', EXPLICIT_DARK],
])('the %s theme contrast', (_which, opening) => {
  const token = darkTokens(opening);

  test('placeholder text passes 4.5 to 1 on page, bar, control and selected', () => {
    for (const surface of ['page', 'bar', 'control', 'selected']) {
      expect(
        contrast(token('--color-text-placeholder'), token(`--color-surface-${surface}`)),
        surface,
      ).toBeGreaterThanOrEqual(4.5);
    }
  });

  test('the checkbox ring, the idle dot and the other dots pass 3 to 1 on the page', () => {
    for (const name of [
      'border-control',
      'status-neutral',
      'status-success',
      'status-warning',
      'status-danger',
      'status-info',
    ]) {
      expect(
        contrast(token(`--color-${name}`), token('--color-surface-page')),
        name,
      ).toBeGreaterThanOrEqual(3);
    }
  });

  test('white text passes 4.5 to 1 on the primary button fill, hovered and pressed', () => {
    for (const name of ['accent-fill', 'accent-hover', 'accent-pressed']) {
      expect(
        contrast(token('--color-text-on-accent'), token(`--color-${name}`)),
        name,
      ).toBeGreaterThanOrEqual(4.5);
    }
  });
});

// The video stage is black in both themes: its tokens live in the base block only.
describe('the video stage', () => {
  const css = read('./tokens.css');
  const stage = declaredNames(blockBody(css, ':root {')).filter((n) =>
    n.startsWith('--color-stage'),
  );
  const light = darkTokens(':root {');
  const systemDark = darkTokens(SYSTEM_DARK);
  const explicitDark = darkTokens(EXPLICIT_DARK);

  test('no dark block sets a stage colour, so the stage and its bar are the same in every theme', () => {
    expect(stage).toEqual(expect.arrayContaining(['--color-stage', '--color-stage-bar']));
    for (const opening of [SYSTEM_DARK, EXPLICIT_DARK])
      expect(
        declaredNames(blockBody(css, opening)).filter((n) => n.startsWith('--color-stage')),
      ).toEqual([]);
    for (const name of stage) {
      expect(systemDark(name), name).toBe(light(name));
      expect(explicitDark(name), name).toBe(light(name));
    }
  });

  test('the stage and its bar are black or near-black, never a grey', () => {
    for (const name of ['--color-stage', '--color-stage-bar'])
      expect(luminance(light(name)), name).toBeLessThan(luminance('#1a1a1a'));
  });

  test('text on the stage passes 4.5 to 1, the LQ/HQ items too, and the focus ring 3 to 1', () => {
    for (const surface of ['stage', 'stage-bar', 'stage-raised', 'stage-hover'])
      expect(
        contrast(light('--color-stage-text'), light(`--color-${surface}`)),
        surface,
      ).toBeGreaterThanOrEqual(4.5);
    expect(
      contrast(light('--color-stage-text-secondary'), light('--color-stage-raised')),
    ).toBeGreaterThanOrEqual(4.5);
    expect(
      contrast(light('--color-stage-text-accent'), light('--color-stage-hover')),
    ).toBeGreaterThanOrEqual(4.5);
    for (const surface of ['stage', 'stage-bar', 'stage-raised'])
      expect(
        contrast(light('--color-stage-focus'), light(`--color-${surface}`)),
        surface,
      ).toBeGreaterThanOrEqual(3);
  });

  test('the tile, the picture behind it and the stage bar are painted with the stage tokens', () => {
    const screens = read('../screens/screens.module.css');
    const background = (selector: string) =>
      /background:\s*([^;]+);/.exec(blockBody(screens, `\n${selector} {`))?.[1]?.trim();
    expect(background('.tile')).toBe('var(--color-stage)');
    expect(background('.tileVideo[data-front]')).toBe('var(--color-stage)');
    expect(background('.stageHold')).toBe('var(--color-stage)');
    expect(background('.stageBar')).toBe('var(--color-stage-bar)');
  });
});
