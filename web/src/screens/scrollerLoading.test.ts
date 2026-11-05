import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from 'vitest';
import type { Coverage } from '../api/types';
import {
  TRACK_LOOK,
  barAt,
  loadingAt,
  pillSide,
  prefetchWindow,
  skeletonBars,
  trackStateAt,
  unloadedSpans,
} from './scrollerLoading';
import { qualitiesOf, trackBars } from './scrollerTrack';

const TOP = Date.parse('2026-10-22T12:00:00Z');
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
/** One hour on 600 pixels. */
const VIEW = { topMs: TOP, zoom: 3 };
const at = (minutesAgo: number) => new Date(TOP - minutesAgo * MINUTE).toISOString();
const range = (fromAgo: number, toAgo: number) => ({ start: at(fromAgo), end: at(toAgo) });
const coverage: Coverage = {
  streams: [
    { role: 'main', ranges: [range(40, 20)] },
    { role: 'sub', ranges: [range(55, 5)] },
  ],
  drops: [],
};
const q = qualitiesOf(coverage, ['main', 'sub']);

const css = readFileSync(join(process.cwd(), 'src/screens/screens.module.css'), 'utf8');
/** The declarations of the first rule whose selector is exactly `selector`. */
function rule(selector: string, from = 0): string {
  const start = css.indexOf(`\n${selector} {`, from);
  expect(start, `a rule for ${selector}`).toBeGreaterThanOrEqual(0);
  return css.slice(start, css.indexOf('}', start));
}

test('the track says three states by thickness and shade: full 6 px, low 3 px at 55 %, nothing', () => {
  expect(TRACK_LOOK.full).toEqual({ thicknessPx: 6, opacity: 1 });
  expect(TRACK_LOOK.low).toEqual({ thicknessPx: 3, opacity: 0.55 });
  expect(TRACK_LOOK.nothing.thicknessPx).toBe(0);

  // A known coverage: both qualities 40 to 20 minutes ago, low only 55 to 40 and 20 to 5.
  expect(trackStateAt(q, TOP - 30 * MINUTE)).toBe('full');
  expect(trackStateAt(q, TOP - 50 * MINUTE)).toBe('low');
  expect(trackStateAt(q, TOP - 10 * MINUTE)).toBe('low');
  expect(trackStateAt(q, TOP - 58 * MINUTE)).toBe('nothing');
  expect(trackStateAt(q, TOP - MINUTE)).toBe('nothing');
  expect(trackBars(q, VIEW, 600).map((bar) => bar.shade)).toEqual(['low', 'full', 'low']);
});

test('the stylesheet draws what the look says: a full 6 px bar, a half-width bar at 55 %, centred on the same axis', () => {
  // The full bar: the 6 px token the look names.
  expect(rule('.scrollerTrackBar')).toContain('width: var(--space-1-5)');
  // The low bar: half of it, softer, moved in by a quarter each side so the axis is the same.
  const low = rule(".scrollerTrackBar[data-shade='low']");
  expect(low).toContain('opacity: 0.55');
  expect(low).toContain('width: calc(var(--space-1-5) / 2)');
  expect(low).toContain('var(--space-1-5) / 4');
});

test('the prefetch window is the view and one view above and below, in whole minutes, never past now', () => {
  const MAX = 31 * 24 * HOUR;
  // Viewing the last hour, live: one more hour above (earlier); nothing below (it is the future).
  expect(prefetchWindow(VIEW, TOP, MAX)).toEqual({ fromMs: TOP - 2 * HOUR, toMs: TOP });
  // Viewing 3 to 2 hours ago: an hour either side.
  const past = { topMs: TOP - 2 * HOUR, zoom: 3 };
  expect(prefetchWindow(past, TOP, MAX)).toEqual({ fromMs: TOP - 4 * HOUR, toMs: TOP - HOUR });
  // The minute after now, not the second.
  const ticking = { topMs: TOP + 20_000, zoom: 3 };
  expect(prefetchWindow(ticking, TOP + 20_000, MAX).toMs).toBe(TOP + MINUTE);
  // Never wider than the box answers: the view's own range is kept.
  const narrow = prefetchWindow(past, TOP, 90 * MINUTE);
  expect(narrow.toMs - narrow.fromMs).toBeLessThanOrEqual(90 * MINUTE);
  expect(narrow.fromMs).toBeLessThanOrEqual(TOP - 3 * HOUR);
  expect(narrow.toMs).toBeGreaterThanOrEqual(TOP - 2 * HOUR);
});

test('the skeleton spans are what the view shows and none of the held blocks hold', () => {
  // Two blocks held with a hole between them (one too old to draw): the hole is the skeleton.
  const held = [
    { fromMs: TOP - 4 * HOUR, toMs: TOP - 40 * MINUTE },
    { fromMs: TOP - 20 * MINUTE, toMs: TOP },
  ];
  expect(unloadedSpans(VIEW, held, TOP)).toEqual([
    { startMs: TOP - 40 * MINUTE, endMs: TOP - 20 * MINUTE },
  ]);
  // Blocks that touch are one: no seam.
  const touching = [
    { fromMs: TOP - 2 * HOUR, toMs: TOP - 30 * MINUTE },
    { fromMs: TOP - 30 * MINUTE, toMs: TOP },
  ];
  expect(unloadedSpans(VIEW, touching, TOP + 30_000)).toEqual([]);
  // None held: the whole view.
  expect(unloadedSpans(VIEW, [], TOP)).toEqual([{ startMs: TOP - HOUR, endMs: TOP }]);
});

test('the skeleton spans are what the view shows and the loaded window does not hold', () => {
  const loaded = { fromMs: TOP - 3 * HOUR, toMs: TOP - 30 * MINUTE };
  // Nothing loaded: the whole view, up to now.
  expect(unloadedSpans(VIEW, null, TOP)).toEqual([{ startMs: TOP - HOUR, endMs: TOP }]);
  // Loaded to half an hour ago (not near now): the newer half is unloaded.
  expect(unloadedSpans(VIEW, loaded, TOP)).toEqual([{ startMs: TOP - 30 * MINUTE, endMs: TOP }]);
  // A view wholly inside the window: no skeleton.
  expect(unloadedSpans({ topMs: TOP - 90 * MINUTE, zoom: 3 }, loaded, TOP)).toEqual([]);
  // A view that starts before the window and ends inside it: the older part is unloaded.
  expect(unloadedSpans({ topMs: TOP - 150 * MINUTE, zoom: 3 }, loaded, TOP)).toEqual([
    { startMs: TOP - 3 * HOUR - 30 * MINUTE, endMs: TOP - 3 * HOUR },
  ]);
  // A view wider than the window: both ends.
  expect(unloadedSpans({ topMs: TOP - 20 * MINUTE, zoom: 6 }, loaded, TOP)).toHaveLength(2);
  // A window that reaches to the last minute is complete to now: the seconds since are no gap.
  const fresh = { fromMs: TOP - 3 * HOUR, toMs: TOP };
  expect(unloadedSpans(VIEW, fresh, TOP + 40_000)).toEqual([]);
  // The future is no gap either.
  expect(unloadedSpans({ topMs: TOP + 10 * MINUTE, zoom: 3 }, null, TOP)).toEqual([
    { startMs: TOP - 50 * MINUTE, endMs: TOP },
  ]);
});

test('a skeleton bar is placed like the track, and a moment in it is loading', () => {
  const spans = [{ startMs: TOP - 30 * MINUTE, endMs: TOP }];
  // An hour on 600 px: ten pixels a minute, the top of the scale is now.
  expect(skeletonBars(spans, VIEW, 600)).toEqual([{ top: 0, height: 300 }]);
  expect(loadingAt(spans, TOP - 10 * MINUTE)).toBe(true);
  expect(loadingAt(spans, TOP - 40 * MINUTE)).toBe(false);
});

test('the bar under a moment is the run of one state it is in', () => {
  const bars = trackBars(q, VIEW, 600);
  expect(barAt(bars, TOP - 30 * MINUTE)?.shade).toBe('full');
  expect(barAt(bars, TOP - 50 * MINUTE)?.shade).toBe('low');
  expect(barAt(bars, TOP - 58 * MINUTE)).toBeNull();
});

test('the hover pill keeps to its side of the line unless the playhead is there, and hides on it', () => {
  // A 20 px pill and a 20 px playhead pill, centred on its line at 100.
  expect(pillSide(300, 100, 20, 20)).toBe('before');
  expect(pillSide(300, null, 20, 20)).toBe('before');
  // Just under the playhead: above the line would cover it, below does not.
  expect(pillSide(115, 100, 20, 20)).toBe('after');
  // Just above it: above the line is clear.
  expect(pillSide(70, 100, 20, 20)).toBe('before');
  // On it: both would cover it.
  expect(pillSide(102, 100, 20, 20)).toBe('hidden');
  // A two-line pill is taller: the same pointer that cleared a short pill may not clear it.
  expect(pillSide(125, 100, 40, 20)).toBe('after');
});

test('while loading the track breathes once per --motion-skeleton and never in the accent; reduced motion is a dotted line', () => {
  const skeleton = rule('.scrollerSkeleton');
  expect(skeleton).toContain(
    'animation: scroller-breathe var(--motion-skeleton) ease-in-out infinite',
  );
  expect(skeleton).not.toContain('--color-accent');
  expect(skeleton).toContain('var(--color-border-control)');
  const media = css.indexOf('@media (prefers-reduced-motion: reduce) {\n  .scrollerSkeleton');
  expect(media).toBeGreaterThanOrEqual(0);
  const reduced = css.slice(media, css.indexOf('\n}\n', media));
  expect(reduced).toContain('dotted');
  expect(reduced).toContain('animation: none');
  // The real track fades in over --motion-base, and only with motion.
  expect(rule('.scrollerTrackBar', css.indexOf('Real footage fades in'))).toContain(
    'animation: scroller-fade-in var(--motion-base) var(--ease-out)',
  );
});

test('the pill also keeps inside the scale: it flips at an end, and takes the roomier side when neither fits', () => {
  const bounds = { from: -12, to: 612 };
  expect(pillSide(300, null, 20, 20, bounds)).toBe('before');
  expect(pillSide(5, null, 20, 20, bounds)).toBe('after');
  expect(pillSide(605, null, 20, 20, bounds)).toBe('before');
  // A pill taller than the room either side goes where less of it is outside.
  expect(pillSide(5, null, 40, 20, { from: 0, to: 30 })).toBe('after');
  // The playhead still wins over the end: it is never covered.
  expect(pillSide(5, 15, 20, 20, bounds)).toBe('before');
});

test('the hover pill is cut with an ellipsis inside the scroller', () => {
  const from = css.indexOf('A long time is cut');
  expect(rule('.scrollerHoverPill', from)).toContain('max-width');
  expect(rule('.scrollerHoverTime', from)).toContain('text-overflow: ellipsis');
});
