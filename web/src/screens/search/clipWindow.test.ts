import { afterEach, expect, test } from 'vitest';
import {
  clipGrows,
  clipPositionMs,
  clipWindowOf,
  fractionOf,
  holesIn,
  neighboursOf,
  playStartOf,
  playWindowOf,
  readClipSpeed,
  sliderTarget,
  timeAtFraction,
  writeClipSpeed,
} from './clipWindow';

const START = Date.parse('2026-10-24T11:00:00Z');
const event = (end: number | null) => ({
  id: 'e',
  source: 'onvif',
  kind: 'motion',
  cameraId: 'gate',
  severity: 'info' as const,
  start: new Date(START).toISOString(),
  end: end === null ? null : new Date(end).toISOString(),
  message: '',
});

afterEach(() => {
  window.localStorage.removeItem('bullseye.search.speed');
});

test('the window runs from the camera pre-roll before the event to its post-roll after', () => {
  const clip = clipWindowOf(
    { event: event(START + 20_000), preRollMs: 3000, postRollMs: 7000 },
    START + 3_600_000,
  );

  expect(clip).toEqual({
    fromMs: START - 3000,
    toMs: START + 27_000,
    eventStartMs: START,
    eventEndMs: START + 20_000,
  });
});

test('without rolls from the server the built in defaults hold', () => {
  const clip = clipWindowOf({ event: event(START + 20_000) }, START + 3_600_000);

  expect([clip.fromMs, clip.toMs]).toEqual([START - 5000, START + 30_000]);
});

test('an event still going on runs up to now and grows with it', () => {
  const at = (now: number) => clipWindowOf({ event: event(null), preRollMs: 5000 }, now);

  expect([at(START + 10_000).toMs, at(START + 10_000).eventEndMs]).toEqual([
    START + 10_000,
    START + 10_000,
  ]);
  expect(at(START + 12_000).toMs).toBe(START + 12_000);
});

test('the post roll stops at now for an event that just ended', () => {
  const clip = clipWindowOf({ event: event(START + 10_000), postRollMs: 10_000 }, START + 12_000);

  expect(clip.toMs).toBe(START + 12_000);
});

test('a 2 s event plays with its pre-roll and post-roll: the clip is all three long', () => {
  const hit = { event: event(START + 2000), preRollMs: 5000, postRollMs: 10_000 };
  const clip = clipWindowOf(hit, START + 3_600_000);

  expect(clip.toMs - clip.fromMs).toBe(17_000);
});

test('an event that ended inside its post-roll still grows: its clip reaches its whole length later', () => {
  // The Events page (2026-11-27): opened 5 s after a 2 s event ended, its clip was 12 s long
  // and stayed so, though the camera's post-roll is 10 s.
  const hit = { event: event(START + 2000), preRollMs: 5000, postRollMs: 10_000 };

  expect(clipGrows(hit, START + 7000)).toBe(true);
  expect(clipGrows(hit, START + 12_000)).toBe(false);
  expect(clipGrows({ event: event(null) }, START + 3_600_000)).toBe(true);
  const later = clipWindowOf(hit, START + 12_000);
  expect(later.toMs - later.fromMs).toBe(17_000);
});

test("the position in a clip is from the clip's start, never below nought nor past its length", () => {
  const clip = { fromMs: START - 5000, toMs: START + 7000 };

  expect(clipPositionMs(clip, START)).toBe(5000);
  expect(clipPositionMs(clip, START + 18_000)).toBe(12_000);
  expect(clipPositionMs(clip, START - 9000)).toBe(0);
});

test('an event that ended after the player was opened keeps its whole span, never cut at a stale now', () => {
  // The player was opened before the event began (the pane stays while another event is chosen).
  const clip = clipWindowOf(
    { event: event(START + 20_000), preRollMs: 3000, postRollMs: 7000 },
    START - 60_000,
  );

  expect([clip.eventStartMs, clip.eventEndMs]).toEqual([START, START + 20_000]);
  expect(clip.toMs).toBeGreaterThanOrEqual(START + 20_000);
});

test('playback starts the lead-in before the event, never before the window', () => {
  const clip = clipWindowOf(
    { event: event(START + 20_000), preRollMs: 5000, postRollMs: 10_000 },
    START + 3_600_000,
  );

  expect(playStartOf(clip, 3000)).toBe(START - 3000);
  expect(playStartOf(clip, 8000)).toBe(START - 5000);
  expect(playStartOf(clip, 0)).toBe(START);
  // The window is the camera's rolls; the lead-in moves only the start.
  expect(playWindowOf(clip, 3000)).toEqual({
    fromMs: START - 5000,
    toMs: START + 30_000,
    startMs: START - 3000,
    span: { startMs: START, endMs: START + 20_000 },
  });
});

test('a moment and its place on the bar convert both ways and clamp to the window', () => {
  const clip = { fromMs: 1000, toMs: 11_000 };

  expect(fractionOf(clip, 6000)).toBe(0.5);
  expect(fractionOf(clip, 0)).toBe(0);
  expect(fractionOf(clip, 99_000)).toBe(1);
  expect(timeAtFraction(clip, 0.25)).toBe(3500);
  expect(timeAtFraction(clip, -1)).toBe(1000);
  expect(timeAtFraction(clip, 2)).toBe(11_000);
});

test('the keys move a second, ten with shift or a page key, and home and end go to the ends', () => {
  const clip = { fromMs: 0, toMs: 30_000 };

  expect(sliderTarget('ArrowRight', false, 5000, clip)).toBe(6000);
  expect(sliderTarget('ArrowUp', false, 5000, clip)).toBe(6000);
  expect(sliderTarget('ArrowLeft', false, 5000, clip)).toBe(4000);
  expect(sliderTarget('ArrowRight', true, 5000, clip)).toBe(15_000);
  expect(sliderTarget('ArrowLeft', true, 5000, clip)).toBe(0);
  expect(sliderTarget('PageUp', false, 25_000, clip)).toBe(30_000);
  expect(sliderTarget('Home', false, 5000, clip)).toBe(0);
  expect(sliderTarget('End', false, 5000, clip)).toBe(30_000);
  expect(sliderTarget('a', false, 5000, clip)).toBeNull();
});

test('the holes are the parts of the window with no footage', () => {
  const clip = { fromMs: 0, toMs: 100 };

  expect(holesIn(clip, null)).toEqual([]);
  expect(holesIn(clip, [])).toEqual([{ startMs: 0, endMs: 100 }]);
  expect(
    holesIn(clip, [
      { startMs: -50, endMs: 20 },
      { startMs: 40, endMs: 60 },
      { startMs: 90, endMs: 200 },
    ]),
  ).toEqual([
    { startMs: 20, endMs: 40 },
    { startMs: 60, endMs: 90 },
  ]);
  expect(holesIn(clip, [{ startMs: 10, endMs: 80 }])).toEqual([
    { startMs: 0, endMs: 10 },
    { startMs: 80, endMs: 100 },
  ]);
});

test('the neighbours of a result in a newest first list are the older below and the newer above', () => {
  const items = ['c', 'b', 'a'].map((id) => ({ event: { id } }));

  expect(neighboursOf(items, 'b')).toEqual({ earlier: items[2], later: items[0] });
  expect(neighboursOf(items, 'c')).toEqual({ earlier: items[1], later: null });
  expect(neighboursOf(items, 'a')).toEqual({ earlier: null, later: items[1] });
  expect(neighboursOf(items, 'z')).toEqual({ earlier: null, later: null });
});

test('the speed is remembered, and a stored value that is not a speed reads as 1x', () => {
  expect(readClipSpeed()).toBe(1);
  writeClipSpeed(4);
  expect(readClipSpeed()).toBe(4);
  window.localStorage.setItem('bullseye.search.speed', '16');
  expect(readClipSpeed()).toBe(1);
});
