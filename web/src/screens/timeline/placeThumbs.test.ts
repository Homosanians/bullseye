import { expect, test } from 'vitest';
import type { BoxEventModel } from '../../api/types';
import { DEFAULT_ZOOM, spanAt } from '../timeScale';
import { foldMarks } from './foldMarks';
import { THUMB_GAP_PX, groupThumbs, placeGroups, placeThumbs } from './placeThumbs';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
/** An hour on 600 px: ten pixels a minute from the top (now). */
const VIEW = { topMs: NOW, zoom: DEFAULT_ZOOM };

const event = (id: string, minutesAgo: number): BoxEventModel => ({
  id,
  source: 'onvif_profile_m',
  kind: 'person',
  cameraId: 'gate',
  severity: 'info',
  start: new Date(NOW - minutesAgo * MINUTE).toISOString(),
  end: null,
  message: 'Gate: person',
});

/** An event every three minutes for three hours: far more than fit at a phone's sizes. */
const busy = Array.from({ length: 60 }, (_, index) => event(`e${String(index)}`, 2 + 3 * index));

test('pictures far apart each lie at their event start', () => {
  const placed = placeThumbs([event('a', 10), event('b', 30)], VIEW, 600, 54);
  expect(placed.map((one) => [one.event.id, one.along, one.hidden])).toEqual([
    ['b', 300, 0],
    ['a', 100, 0],
  ]);
});

test('a picture has its kind badge only where the scale does not show the kind', () => {
  const vehicle = (id: string, minutesAgo: number) => ({
    ...event(id, minutesAgo),
    kind: 'vehicle',
  });
  // An hour on 600 px, ten pixels a minute; pictures 54 px long and 4 apart share one within 58 px;
  // marks within 44 px (`FOLD_GAP_PX`) fold into one count pill.
  const placed = placeThumbs(
    [
      event('a', 5),
      // Same kind, 5 minutes apart: two marks of their own (50 px), one picture: the marks show it.
      event('b', 20),
      event('c', 25),
      // Same kind, a minute apart: one count pill, which shows a number, not the kind.
      event('d', 35),
      event('e', 36),
      // Kinds mixed in one count pill.
      vehicle('f', 50),
      event('g', 51),
    ],
    VIEW,
    600,
    54,
  );
  expect(placed.map((one) => [one.event.id, one.hidden, one.badge])).toEqual([
    ['g', 1, true],
    ['e', 1, true],
    ['c', 1, false],
    ['a', 0, false],
  ]);
});

test('every picture lies level with its mark, at the ends of the scale too', () => {
  // A minute ago is 10 px from the top: the picture is not pushed down to keep it whole.
  const [near] = placeThumbs([event('a', 1)], VIEW, 600, 54, THUMB_GAP_PX, 12);
  expect(near && [near.along, near.markAlong]).toEqual([10, 10]);
  for (const one of placeThumbs(busy, VIEW, 600, 54)) expect(one.along).toBe(one.markAlong);
  for (const one of placeThumbs(busy, { topMs: NOW - 7 * MINUTE, zoom: 2.4 }, 437, 191))
    expect(one.along).toBe(one.markAlong);
});

test('a picture that would overlap the one before it is hidden and counted in its plus badge', () => {
  // 30, 28 and 26 minutes ago are 20 px apart: the later two hide behind the earliest.
  const placed = placeThumbs(
    [event('c', 26), event('a', 30), event('b', 28), event('d', 10)],
    VIEW,
    600,
    54,
  );
  expect(placed.map((one) => [one.event.id, one.hidden])).toEqual([
    ['a', 2],
    ['d', 0],
  ]);
});

test('two pictures exactly a picture and a gap apart both show', () => {
  const apart = (54 + THUMB_GAP_PX) / 10; // minutes
  const placed = placeThumbs([event('a', 30), event('b', 30 - apart)], VIEW, 600, 54);
  expect(placed.map((one) => one.hidden)).toEqual([0, 0]);
});

test('which events share a picture depends on the zoom only, never on where the view is scrolled', () => {
  for (const [lengthPx, tall] of [
    [600, 54],
    [437, (340 * 9) / 16],
  ] as const) {
    const groups = (topMs: number) =>
      new Map(
        placeThumbs(busy, { topMs, zoom: DEFAULT_ZOOM }, lengthPx, tall, THUMB_GAP_PX, 12).map(
          (one) => [one.event.id, { hidden: one.hidden, along: one.along }],
        ),
      );
    const before = groups(NOW);
    // Scrolled back by small steps: every picture still in sight keeps its "+N", and moves with the
    // content by exactly the step.
    for (const minutes of [0.1, 0.7, 1.3, 4, 11]) {
      const after = groups(NOW - minutes * MINUTE);
      const pxPerMinute = lengthPx / 60;
      let shared = 0;
      for (const [id, one] of after) {
        const was = before.get(id);
        if (!was) continue;
        shared += 1;
        expect(one.hidden).toBe(was.hidden);
        expect(one.along).toBeCloseTo(was.along - minutes * pxPerMinute, 6);
      }
      expect(shared).toBeGreaterThan(0);
    }
  }
});

test('the groups are made from the zoom and the events alone', () => {
  // The same events, in any order, make the same groups; the view's top is not an input.
  const a = groupThumbs(busy, spanAt(DEFAULT_ZOOM), 600, 54);
  const b = groupThumbs([...busy].reverse(), spanAt(DEFAULT_ZOOM), 600, 54);
  expect(b).toEqual(a);
  expect(a.reduce((sum, one) => sum + 1 + one.hidden, 0)).toBe(busy.length);
});

test('every picture lies level with a mark’s pill, so its straight line ends on one', () => {
  // Marks fold 44 px apart, pictures need a picture and a gap: a picture takes in whole marks.
  const crowded = [...busy, event('x', 2.5), event('y', 3.5), event('z', 20.2)];
  for (const [topMs, zoom, lengthPx, tall] of [
    [NOW, DEFAULT_ZOOM, 600, 54],
    [NOW - 13 * MINUTE, 2, 437, (340 * 9) / 16],
    [NOW - 40 * MINUTE, 3.5, 700, 54],
  ] as const) {
    const view = { topMs, zoom };
    const pills = foldMarks(crowded, view, lengthPx, NOW).map((mark) => mark.startY);
    const placed = placeThumbs(crowded, view, lengthPx, tall);
    expect(placed.length).toBeGreaterThan(0);
    for (const one of placed.filter((item) => item.along >= 0 && item.along <= lengthPx))
      expect(pills.some((pill) => Math.abs(pill - one.along) < 1e-6)).toBe(true);
    // Every event is in one picture: its own, or counted in a "+N".
    const all = groupThumbs(crowded, spanAt(zoom), lengthPx, tall);
    expect(all.reduce((sum, one) => sum + 1 + one.hidden, 0)).toBe(crowded.length);
  }
});

test('pictures never overlap, and every event is shown or counted', () => {
  for (const widthPx of [96, 255, 340]) {
    const tall = (widthPx * 9) / 16;
    const groups = groupThumbs(busy, spanAt(DEFAULT_ZOOM), 600, tall);
    expect(groups.reduce((sum, one) => sum + 1 + one.hidden, 0)).toBe(busy.length);
    for (const topMs of [NOW, NOW - 17 * MINUTE, NOW - 61 * MINUTE]) {
      const placed = placeGroups(groups, { topMs, zoom: DEFAULT_ZOOM }, 600, tall, 0);
      expect(placed.length).toBeGreaterThanOrEqual(2);
      const sorted = [...placed].sort((a, b) => a.along - b.along);
      for (let index = 1; index < sorted.length; index += 1) {
        const above = sorted[index - 1];
        const below = sorted[index];
        if (!above || !below) continue;
        // Middles at least a picture and the gap apart: their boxes never meet.
        expect(below.along - above.along).toBeGreaterThanOrEqual(tall + THUMB_GAP_PX - 1e-6);
      }
    }
  }
});

test('a picture partly past an end is still drawn, to be cut by the scroller’s edge; one wholly past it is not', () => {
  // 2 minutes ago is 20 px down: a 54 px picture reaches 7 px above the top, within the 12 px inset.
  const placed = placeThumbs([event('a', 2), event('gone', 70)], VIEW, 600, 54, THUMB_GAP_PX, 12);
  expect(placed.map((one) => [one.event.id, one.along])).toEqual([['a', 20]]);
  // 62 minutes ago is 20 px past the foot: the top of its picture is still in the strip.
  const below = placeThumbs([event('b', 62)], VIEW, 600, 54, THUMB_GAP_PX, 12);
  expect(below).toHaveLength(1);
  expect(below[0]?.along).toBeCloseTo(620, 6);
  // An event in the future (a clock ahead) or long past draws nothing.
  expect(placeThumbs([event('old', 90), event('future', -5)], VIEW, 600, 54)).toEqual([]);
});

test('a scale shorter than one picture shows none', () => {
  expect(placeThumbs(busy, VIEW, 50, 96)).toEqual([]);
});

test('a group carries every event it shows or counts, so a card can say how many and of which kinds', () => {
  // Ten pixels a minute; a phone's card is 72 px high: 20, 21 and 22 minutes ago share one card.
  const vehicle = { ...event('v', 21), kind: 'vehicle' };
  const placed = placeThumbs(
    [event('a', 22), vehicle, event('c', 20), event('d', 40)],
    VIEW,
    600,
    72,
  );
  expect(placed.map((one) => [one.event.id, one.events.map((each) => each.id).sort()])).toEqual([
    ['d', ['d']],
    ['a', ['a', 'c', 'v']],
  ]);
  for (const one of placed) expect(one.events).toHaveLength(one.hidden + 1);
});
