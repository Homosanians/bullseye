import { readFileSync } from 'node:fs';
import { expect, test } from 'vitest';
import { asQuality, preparesMain, resolveQuality, streamFor } from './liveQuality';

const BOTH = ['main', 'sub'] as const;

test('a camera’s own quality beats the global one, and a camera that sets none follows it', () => {
  expect(resolveQuality('low', 'high')).toBe('low');
  expect(resolveQuality('auto', 'high')).toBe('auto');
  expect(resolveQuality(null, 'high')).toBe('high');
});

test('a value nobody knows is auto', () => {
  expect(asQuality('high')).toBe('high');
  expect(asQuality('ultra')).toBe('auto');
  expect(asQuality(undefined)).toBe('auto');
});

test.each([
  ['auto', 'grid', 'sub'],
  ['auto', 'stage', 'main'],
  ['auto', 'thumbnail', 'sub'],
  ['high', 'grid', 'main'],
  ['high', 'stage', 'main'],
  ['high', 'thumbnail', 'sub'],
  ['low', 'grid', 'sub'],
  ['low', 'stage', 'sub'],
  ['low', 'thumbnail', 'sub'],
] as const)('%s plays %s on the %s stream', (quality, place, role) => {
  expect(streamFor(quality, place, BOTH)).toBe(role);
});

test('a camera with one stream plays what it has, whatever is asked', () => {
  for (const quality of ['auto', 'high', 'low'] as const) {
    for (const place of ['grid', 'stage', 'thumbnail'] as const) {
      expect(streamFor(quality, place, ['main'])).toBe('main');
      expect(streamFor(quality, place, ['sub'], 'main')).toBe('sub');
    }
  }
});

test('in low the LQ/HQ buttons still switch the large view, and the tile’s switch the grid', () => {
  expect(streamFor('low', 'stage', BOTH, 'main')).toBe('main');
  expect(streamFor('low', 'grid', BOTH, 'main')).toBe('main');
  expect(streamFor('high', 'stage', BOTH, 'sub')).toBe('sub');
});

test('a thumbnail stays on sub, even for a pick', () => {
  expect(streamFor('high', 'thumbnail', BOTH, 'main')).toBe('sub');
});

test('only auto opens a main stream out of sight for a tile that is hovered', () => {
  expect(preparesMain('auto')).toBe(true);
  expect(preparesMain('high')).toBe(false);
  expect(preparesMain('low')).toBe(false);
});

test('the picture in front fills its box with the tile colour, so the one behind never shows round it', () => {
  // A real layout is not available here; the rule is in the style sheet, and this keeps it there.
  const css = readFileSync('src/screens/screens.module.css', 'utf8');
  const rule = /\.tileVideo\[data-front\]\s*\{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(rule).toMatch(/background:\s*var\(--color-surface-inverse\)/);
  // Dimming is by brightness: opacity would let the old picture through the new one.
  expect(css).not.toMatch(/\.tile:not\(\[data-state='playing'\]\) \.tileVideo\s*\{[^}]*opacity/);
});
