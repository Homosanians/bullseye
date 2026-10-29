import { expect, test } from 'vitest';
import type { RecordedSegment } from '../api/types';
import {
  around,
  codecOfInit,
  nextToFetch,
  offsetSeconds,
  place,
  startAt,
  subtract,
  timeToX,
  toSpans,
  xToTime,
} from './playbackSchedule';

const T0 = Date.parse('2026-10-13T08:00:00.000Z');
const segment = (offsetSeconds: number, seconds = 60, open = false): RecordedSegment => ({
  start: new Date(T0 + offsetSeconds * 1000).toISOString(),
  durationMs: seconds * 1000,
  sizeBytes: 1000,
  open,
  audio: null,
});

// Three minutes, a hole of five, then one more and the segment being written.
const FOOTAGE = place([
  segment(0),
  segment(60),
  segment(120),
  segment(480),
  segment(540, 12, true),
]);

test('a click inside a segment starts in that segment at that moment', () => {
  expect(startAt(FOOTAGE, T0 + 90_000)).toEqual({ index: 1, atMs: T0 + 90_000 });
  expect(startAt(FOOTAGE, T0)).toEqual({ index: 0, atMs: T0 });
});

test('a click on the boundary of two segments belongs to the later one', () => {
  expect(startAt(FOOTAGE, T0 + 60_000)).toEqual({ index: 1, atMs: T0 + 60_000 });
  expect(startAt(FOOTAGE, T0 + 59_999)).toEqual({ index: 0, atMs: T0 + 59_999 });
});

test('a click in a gap starts at the next footage', () => {
  expect(startAt(FOOTAGE, T0 + 200_000)).toEqual({ index: 3, atMs: T0 + 480_000 });
  expect(startAt(FOOTAGE, T0 + 180_000)).toEqual({ index: 3, atMs: T0 + 480_000 });
  expect(startAt(FOOTAGE, T0 - 3_600_000)).toEqual({ index: 0, atMs: T0 });
});

test('a click after the last footage plays nothing', () => {
  expect(startAt(FOOTAGE, T0 + 552_000)).toBeNull();
  expect(startAt([], T0)).toBeNull();
});

test('a click in the segment being written plays what is there', () => {
  expect(startAt(FOOTAGE, T0 + 545_000)).toEqual({ index: 4, atMs: T0 + 545_000 });
});

test('each file is placed by its own start time, counted from the first one played', () => {
  const [, second, third, fourth] = FOOTAGE.map((item) => item.startMs);
  const origin = second ?? NaN;

  expect(offsetSeconds(second ?? NaN, origin)).toBe(0);
  expect(offsetSeconds(third ?? NaN, origin)).toBe(60);
  // Across the hole the offset jumps with the clock: the player's time stays wall time minus the origin.
  expect(offsetSeconds(fourth ?? NaN, origin)).toBe(420);
  expect(offsetSeconds(T0 + 250, T0)).toBe(0.25);
});

test('segments that overlap or arrive out of order are put in order and the overlap is cut', () => {
  const placed = place([segment(60), segment(0, 65), segment(0, 65)]);

  expect(placed.map((item) => [item.startMs - T0, item.endMs - T0])).toEqual([
    [0, 60_000],
    [60_000, 120_000],
  ]);
});

test('a segment without a length or without a time is left out', () => {
  const broken = { ...segment(0), start: 'yesterday' };
  expect(place([broken, segment(60, 0), segment(120)]).map((item) => item.startMs - T0)).toEqual([
    120_000,
  ]);
});

test('the next file to fetch is the first that reaches past what was fetched', () => {
  expect(nextToFetch(FOOTAGE, T0 + 60_000)).toBe(1);
  expect(nextToFetch(FOOTAGE, T0 + 59_999)).toBe(0);
  expect(nextToFetch(FOOTAGE, T0 + 180_000)).toBe(3);
  expect(nextToFetch(FOOTAGE, T0 + 552_000)).toBeNull();
});

test('time and position on the bar convert both ways and stay inside the bar', () => {
  expect(timeToX(T0 + 30_000, T0, T0 + 60_000, 600)).toBe(300);
  expect(xToTime(300, T0, T0 + 60_000, 600)).toBe(T0 + 30_000);
  expect(timeToX(T0 - 5, T0, T0 + 60_000, 600)).toBe(0);
  expect(timeToX(T0 + 70_000, T0, T0 + 60_000, 600)).toBe(600);
  expect(timeToX(T0, T0, T0, 600)).toBe(0);
  expect(xToTime(9_999, T0, T0 + 60_000, 600)).toBe(T0 + 60_000);
  expect(xToTime(-5, T0, T0 + 60_000, 600)).toBe(T0);
  expect(xToTime(10, T0, T0 + 60_000, 0)).toBe(T0);
});

test('what lies around a moment: inside, in a gap, before the oldest, after the newest', () => {
  const spans = toSpans([
    { start: new Date(T0 + 100_000).toISOString(), end: new Date(T0 + 200_000).toISOString() },
    { start: new Date(T0).toISOString(), end: new Date(T0 + 50_000).toISOString() },
  ]);

  expect(around(spans, T0 + 10_000)).toEqual({
    inside: true,
    previousEndMs: null,
    nextStartMs: null,
  });
  expect(around(spans, T0 + 60_000)).toEqual({
    inside: false,
    previousEndMs: T0 + 50_000,
    nextStartMs: T0 + 100_000,
  });
  expect(around(spans, T0 - 1)).toEqual({
    inside: false,
    previousEndMs: null,
    nextStartMs: T0,
  });
  expect(around(spans, T0 + 200_000)).toEqual({
    inside: false,
    previousEndMs: T0 + 200_000,
    nextStartMs: null,
  });
});

test('the parts of one coverage that another does not have', () => {
  const span = (from: number, to: number) => ({ startMs: T0 + from, endMs: T0 + to });

  expect(subtract([span(0, 100)], [span(20, 30), span(50, 60)])).toEqual([
    span(0, 20),
    span(30, 50),
    span(60, 100),
  ]);
  expect(subtract([span(0, 100)], [span(-10, 200)])).toEqual([]);
  expect(subtract([span(0, 100)], [])).toEqual([span(0, 100)]);
  expect(subtract([span(0, 10), span(20, 30)], [span(5, 25)])).toEqual([span(0, 5), span(25, 30)]);
});

function box(type: string, ...parts: Uint8Array[]): Uint8Array {
  const length = 8 + parts.reduce((sum, part) => sum + part.length, 0);
  const bytes = new Uint8Array(length);
  new DataView(bytes.buffer).setUint32(0, length);
  bytes.set(new TextEncoder().encode(type), 4);
  let at = 8;
  for (const part of parts) {
    bytes.set(part, at);
    at += part.length;
  }
  return bytes;
}

const initWith = (entry: string, config: Uint8Array) =>
  box(
    'moov',
    box(
      'trak',
      box(
        'mdia',
        box(
          'minf',
          box('stbl', box('stsd', new Uint8Array(8), box(entry, new Uint8Array(78), config))),
        ),
      ),
    ),
  ).buffer as ArrayBuffer;

test('the codec string is read from the init segment of a file', () => {
  // avcC: version 1, profile 0x64, compatibility 0x00, level 0x1F.
  const avcC = box('avcC', new Uint8Array([1, 0x64, 0x00, 0x1f, 0xff]));

  expect(codecOfInit(initWith('avc1', avcC))).toBe('avc1.64001F');
  expect(codecOfInit(new Uint8Array([1, 2, 3]).buffer)).toBeNull();
  expect(codecOfInit(box('free', new Uint8Array(4)).buffer as ArrayBuffer)).toBeNull();
  // A box that claims more bytes than there are.
  const cut = new Uint8Array(initWith('avc1', avcC)).slice(0, 40);
  expect(codecOfInit(cut.buffer)).toBeNull();
});

test('the H.265 codec string is the one the server gives for the same parameters', () => {
  // As the server's test stream: Main, compatibility flags 1 and 2, level 63, constraint byte 0x90.
  const record = (general: number, compatibility: number[], constraints: number[], level: number) =>
    box(
      'hvcC',
      new Uint8Array([1, general, ...compatibility, ...constraints, level, 0xf0, 0, 0xfc, 0xfd]),
    );

  expect(
    codecOfInit(initWith('hvc1', record(0x01, [0x60, 0, 0, 0], [0x90, 0, 0, 0, 0, 0], 63))),
  ).toBe('hvc1.1.6.L63.90');
  expect(
    codecOfInit(initWith('hvc1', record(0x01, [0x60, 0, 0, 0], [0xb0, 0, 0, 0, 0, 0], 93))),
  ).toBe('hvc1.1.6.L93.B0');
  // High tier, Main 10 (compatibility flag 2 only), two constraint bytes, profile space 1.
  expect(
    codecOfInit(initWith('hev1', record(0x62, [0x20, 0, 0, 0], [0x90, 0x08, 0, 0, 0, 0], 150))),
  ).toBe('hev1.A2.4.H150.90.08');
});

test('where a fast clock left an overlap, the later-written footage is the one that plays', () => {
  // Fourteen segments of ten seconds stamped ahead of the clock, then footage that starts at 70 s and goes on in real time.
  const early = Array.from({ length: 14 }, (_, i) => segment(i * 10, 10));
  const later = Array.from({ length: 14 }, (_, i) => segment(70 + i * 10, 10));

  const placed = place([...later, ...early]);

  expect(placed.map((item) => (item.startMs - T0) / 1000)).toEqual([
    0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160, 170, 180, 190, 200,
  ]);
  // Every moment once, ends meeting starts.
  placed.slice(1).forEach((item, i) => {
    expect(item.startMs).toBe(placed[i]?.endMs);
  });
});

test('an earlier segment that runs into later footage is cut where the later footage begins', () => {
  const placed = place([segment(0, 30), segment(10, 60), segment(70, 10)]);

  // 0-30 and 10-70 do not join; 10-70 and 70-80 do: the first chain started first, so the others win.
  expect(placed.map((item) => [(item.startMs - T0) / 1000, (item.endMs - T0) / 1000])).toEqual([
    [0, 10],
    [10, 70],
    [70, 80],
  ]);
});
