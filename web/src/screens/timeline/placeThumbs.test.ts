import { expect, test } from 'vitest';
import type { BoxEventModel } from '../../api/types';
import { DEFAULT_ZOOM } from '../timeScale';
import { THUMB_GAP_PX, placeThumbs } from './placeThumbs';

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

test('pictures far apart each lie at their event start', () => {
  const placed = placeThumbs([event('a', 10), event('b', 30)], VIEW, 600, 54);
  expect(placed.map((one) => [one.event.id, one.along, one.hidden])).toEqual([
    ['b', 300, 0],
    ['a', 100, 0],
  ]);
});

test('a picture kept whole at an end of the scale still points at its event start', () => {
  // A minute ago is 10 px from the top: the 54 px picture is kept 27 px down, its mark is not.
  const [near] = placeThumbs([event('a', 1)], VIEW, 600, 54);
  expect(near && [near.along, near.markAlong]).toEqual([27, 10]);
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

test('a short scale shows only what fits, and none when not even one fits', () => {
  const events = Array.from({ length: 60 }, (_, i) => event(`e${String(i)}`, i));
  const placed = placeThumbs(events, VIEW, 240, 96);
  expect(placed.length).toBeLessThanOrEqual(Math.floor(240 / 96) + 1);
  expect(placed.reduce((sum, one) => sum + 1 + one.hidden, 0)).toBe(
    events.filter((one) => Date.parse(one.start) >= NOW - 60 * MINUTE).length,
  );
  for (const [i, one] of placed.entries()) {
    const next = placed[i + 1];
    if (next) expect(Math.abs(one.along - next.along)).toBeGreaterThanOrEqual(96 + THUMB_GAP_PX);
    expect(one.along).toBeGreaterThanOrEqual(48);
    expect(one.along).toBeLessThanOrEqual(240 - 48);
  }
  expect(placeThumbs(events, VIEW, 50, 96)).toEqual([]);
});

test('an event outside what the scale shows has no picture', () => {
  expect(placeThumbs([event('old', 90), event('future', -5)], VIEW, 600, 54)).toEqual([]);
});
