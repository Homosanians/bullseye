import { expect, test } from 'vitest';
import type { BoxEventModel } from '../../api/types';
import { DEFAULT_ZOOM } from '../timeScale';
import { foldMarks } from './foldMarks';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;

const event = (id: string, minutesAgo: number, lastsMinutes?: number): BoxEventModel => ({
  id,
  source: 'onvif_profile_m',
  kind: 'person',
  cameraId: 'gate',
  severity: 'info',
  start: new Date(NOW - minutesAgo * MINUTE).toISOString(),
  end:
    lastsMinutes === undefined
      ? new Date(NOW - minutesAgo * MINUTE + 1000).toISOString()
      : new Date(NOW - (minutesAgo - lastsMinutes) * MINUTE).toISOString(),
  message: 'Gate: person',
});

/** Bursts of events, some closer than a fold (4.4 minutes on an hour of 600 px), some not. */
const events = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11].flatMap((burst) =>
  [0, 1.5, 3, 4.2]
    .slice(0, 1 + (burst % 4))
    .map((offset, index) => event(`b${String(burst)}-${String(index)}`, 3 + burst * 9 + offset)),
);

test('a pan never refolds the marks: each fold keeps its events, and moves with the scale', () => {
  const at = (topMs: number) =>
    new Map(
      foldMarks(events, { topMs, zoom: DEFAULT_ZOOM }, 600, NOW)
        .filter((mark) => !mark.clipped && mark.startY > 0)
        .map((mark) => [mark.key, mark]),
    );
  const before = at(NOW);
  for (const minutes of [0.3, 1, 2.7, 5, 13]) {
    const after = at(NOW - minutes * MINUTE);
    let shared = 0;
    for (const [key, mark] of after) {
      const was = before.get(key);
      if (!was) continue;
      shared += 1;
      expect(mark.events.map((one) => one.id)).toEqual(was.events.map((one) => one.id));
      expect(mark.startY).toBeCloseTo(was.startY - minutes * 10, 6);
    }
    expect(shared).toBeGreaterThan(2);
  }
});

test('events that began before the view wait at its foot in one mark, with the last mark when that is near', () => {
  // An hour on 600 px from now: two long events began before it and end inside it.
  const long = [event('old1', 70, 30), event('old2', 80, 40)];
  const alone = foldMarks(long, { topMs: NOW, zoom: DEFAULT_ZOOM }, 600, NOW);
  expect(
    alone.map((mark) => [mark.events.map((one) => one.id), mark.startY, mark.clipped]),
  ).toEqual([[['old1', 'old2'], 600, true]]);
  // A mark 2 minutes above the foot (20 px, within a fold) takes them in.
  const near = foldMarks(
    [event('near', 58), ...long],
    { topMs: NOW, zoom: DEFAULT_ZOOM },
    600,
    NOW,
  );
  expect(near.map((mark) => mark.events.map((one) => one.id))).toEqual([['near', 'old1', 'old2']]);
  // One 10 minutes above the foot keeps its own mark.
  const far = foldMarks([event('far', 50), ...long], { topMs: NOW, zoom: DEFAULT_ZOOM }, 600, NOW);
  expect(far.map((mark) => mark.events.map((one) => one.id))).toEqual([['far'], ['old1', 'old2']]);
});
