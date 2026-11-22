import { afterEach, expect, test, vi } from 'vitest';
import type { Coverage } from '../api/types';
import type { Span } from '../video/playbackSchedule';
import {
  decodedRate,
  DEFAULT_STEP,
  FALLBACK_FRAME_MS,
  GRID_SPEEDS,
  isKeyframeSpeed,
  KEYFRAME_SPEED,
  MAX_DECODED_RATE,
  footageOf,
  FrameMeter,
  frameDurationMs,
  neighboursIn,
  nearestPhoneSpeed,
  nextSpeed,
  PHONE_SPEEDS,
  PREVIOUS_LEAD_MS,
  readStep,
  SPEEDS,
  stepAlong,
  stepOf,
  STEPS,
  stepTarget,
  wheelSpeedOf,
  writeStep,
} from './stepping';

test('the compact speed wheel: a speed off the phone’s list goes to the nearest listed one that way', () => {
  // Listed: one place along, kept at the ends.
  expect(wheelSpeedOf(2, 1, PHONE_SPEEDS)).toBe(4);
  expect(wheelSpeedOf(1, -1, PHONE_SPEEDS)).toBe(1);
  expect(wheelSpeedOf(8, 1, PHONE_SPEEDS)).toBe(8);
  // Not listed: the nearest that way, not the nearest overall.
  expect(wheelSpeedOf(0.5, 1, PHONE_SPEEDS)).toBe(1);
  expect(wheelSpeedOf(3, 1, PHONE_SPEEDS)).toBe(4);
  expect(wheelSpeedOf(3, -1, PHONE_SPEEDS)).toBe(2);
  expect(wheelSpeedOf(16, -1, PHONE_SPEEDS)).toBe(8);
  expect(wheelSpeedOf(0.25, -1, PHONE_SPEEDS)).toBe(1);
  // Past the end that way: the list's end.
  expect(wheelSpeedOf(16, 1, PHONE_SPEEDS)).toBe(8);
});

const T0 = Date.parse('2026-10-13T08:00:00Z');
const MIN = 60_000;
const span = (from: number, to: number): Span => ({
  startMs: T0 + from * MIN,
  endMs: T0 + to * MIN,
});
// Footage from 0 to 10 minutes and from 20 to 30, a gap between.
const FOOTAGE = [span(0, 10), span(20, 30)];
const LOADED = { fromMs: T0 - 60 * MIN, toMs: T0 + 60 * MIN };
const NOW = T0 + 90 * MIN;
const FRAME = 40;

afterEach(() => {
  window.localStorage.clear();
  vi.restoreAllMocks();
});

test('the menu lists a frame, 1 s, 5 s, 10 s, 30 s, 1 min and 10 min, and the speeds 0.25× to 128×', () => {
  expect(STEPS.map((step) => step.label)).toEqual([
    '1 frame',
    '1 s',
    '5 s',
    '10 s',
    '30 s',
    '1 min',
    '10 min',
  ]);
  expect(SPEEDS).toEqual([0.25, 0.5, 1, 2, 4, 8, 16, 32, 64, 128]);
  expect(stepOf(DEFAULT_STEP).ms).toBe(10_000);
});

test('a phone held upright offers only 1×, 2×, 4× and 8×, and the desktop keeps all its speeds', () => {
  expect(PHONE_SPEEDS).toEqual([1, 2, 4, 8]);
  expect(PHONE_SPEEDS.every((speed) => SPEEDS.some((each) => each === speed))).toBe(true);
  expect(SPEEDS).toEqual([0.25, 0.5, 1, 2, 4, 8, 16, 32, 64, 128]);
});

test('32× and above show keyframes only; the decoder never gets more than 16×, and the grid stops at 16×', () => {
  expect(KEYFRAME_SPEED).toBe(32);
  expect(MAX_DECODED_RATE).toBe(16);
  expect(SPEEDS.filter(isKeyframeSpeed)).toEqual([32, 64, 128]);
  expect(isKeyframeSpeed(16)).toBe(false);
  expect(decodedRate(128)).toBe(16);
  expect(decodedRate(16)).toBe(16);
  expect(decodedRate(0.25)).toBe(0.25);
  expect(GRID_SPEEDS).toEqual([0.25, 0.5, 1, 2, 4, 8, 16]);
  expect(nearestPhoneSpeed(64)).toBe(8);
});

test('a speed the phone does not offer is shown as the nearest one it does', () => {
  for (const speed of PHONE_SPEEDS) expect(nearestPhoneSpeed(speed)).toBe(speed);
  expect(nearestPhoneSpeed(0.25)).toBe(1);
  expect(nearestPhoneSpeed(0.5)).toBe(1);
  expect(nearestPhoneSpeed(16)).toBe(8);
  expect(nearestPhoneSpeed(3)).toBe(4);
  expect(nearestPhoneSpeed(2.8)).toBe(2);
  expect(nearestPhoneSpeed(Number.NaN)).toBe(1);
  expect(nearestPhoneSpeed(0)).toBe(1);
});

test('back and forward share one step, remembered in the browser, and the default is 10 s', () => {
  expect(readStep()).toBe('10s');
  // The back button's own step from before moves over once, and the old keys go.
  window.localStorage.setItem('bullseye.playback.step.back', '5s');
  window.localStorage.setItem('bullseye.playback.step.forward', '1m');
  expect(readStep()).toBe('5s');
  expect(window.localStorage.getItem('bullseye.playback.step')).toBe('5s');
  expect(window.localStorage.getItem('bullseye.playback.step.back')).toBeNull();
  expect(window.localStorage.getItem('bullseye.playback.step.forward')).toBeNull();
  writeStep('1m');
  expect(readStep()).toBe('1m');
  // A value this build does not know is not trusted.
  window.localStorage.setItem('bullseye.playback.step', '3h');
  expect(readStep()).toBe('10s');
});

test('the wheel goes one step along the list, larger up, and stops at both ends', () => {
  expect(stepAlong('10s', 1)).toBe('30s');
  expect(stepAlong('10s', -1)).toBe('5s');
  expect(stepAlong('frame', -1)).toBe('frame');
  expect(stepAlong('10m', 1)).toBe('10m');
  const live = STEPS.filter((step) => step.ms !== null);
  expect(stepAlong('1s', -1, live)).toBe('1s');
  // A frame is not in live's list: it goes from the default.
  expect(stepAlong('frame', 1, live)).toBe('30s');
});

test('storage that throws is not an error: the step is the default and writing does nothing', () => {
  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  expect(readStep()).toBe('10s');
  expect(() => {
    writeStep('1m');
  }).not.toThrow();
});

test('the speed keys go along the list and stop at its ends', () => {
  expect(nextSpeed(1, 1)).toBe(2);
  expect(nextSpeed(1, -1)).toBe(0.5);
  expect(nextSpeed(16, 1)).toBe(32);
  expect(nextSpeed(128, 1)).toBe(128);
  // The grid's list ends at 16×; a speed it does not have goes to its nearest end.
  expect(nextSpeed(16, 1, GRID_SPEEDS)).toBe(16);
  expect(nextSpeed(64, -1, GRID_SPEEDS)).toBe(16);
  expect(nextSpeed(0.25, -1)).toBe(0.25);
});

test('a frame is the stream’s frame rate when known, else what the picture measured, else 40 ms', () => {
  expect(frameDurationMs(25, 33)).toBe(40);
  expect(frameDurationMs(30, null)).toBeCloseTo(33.33, 1);
  // A rate the box has not measured (null, 0, nonsense) leaves it to the picture.
  expect(frameDurationMs(null, 33)).toBe(33);
  expect(frameDurationMs(0, 33)).toBe(33);
  expect(frameDurationMs(Number.NaN, 50)).toBe(50);
  expect(frameDurationMs(undefined, null)).toBe(FALLBACK_FRAME_MS);
  expect(FALLBACK_FRAME_MS).toBe(40);
});

test('the frame meter takes the median of the gaps between frames presented one after another', () => {
  const meter = new FrameMeter();
  expect(meter.ms).toBeNull();
  let presented = 10;
  let media = 100;
  for (let frame = 0; frame < 6; frame++) {
    meter.sample(media, presented);
    media += 1 / 25;
    presented += 1;
  }
  expect(meter.ms).toBeCloseTo(40, 3);

  // A seek (the count jumps) and a stall are not frames.
  meter.sample(500, presented + 50);
  meter.sample(500.04, presented + 51);
  expect(meter.ms).toBeCloseTo(40, 3);
  meter.reset();
  expect(meter.ms).toBeNull();
});

test('a step inside footage lands exactly where it says', () => {
  const at = (deltaMs: number, from = T0 + 5 * MIN) =>
    stepTarget({ from, deltaMs, frameMs: FRAME, footage: FOOTAGE, loaded: LOADED, nowMs: NOW });
  expect(at(10_000)).toBe(T0 + 5 * MIN + 10_000);
  expect(at(-FRAME)).toBe(T0 + 5 * MIN - FRAME);
  expect(at(FRAME)).toBe(T0 + 5 * MIN + FRAME);
});

test('a step forward into a gap goes to the start of the next footage', () => {
  const target = stepTarget({
    from: T0 + 9 * MIN,
    deltaMs: 5 * MIN,
    frameMs: FRAME,
    footage: FOOTAGE,
    loaded: LOADED,
    nowMs: NOW,
  });
  expect(target).toBe(T0 + 20 * MIN);
});

test('one frame forward from the last frame of footage goes to the next footage', () => {
  const target = stepTarget({
    from: T0 + 10 * MIN - FRAME,
    deltaMs: FRAME,
    frameMs: FRAME,
    footage: FOOTAGE,
    loaded: LOADED,
    nowMs: NOW,
  });
  expect(target).toBe(T0 + 20 * MIN);
});

test('a step back into a gap goes to the last frame of the footage before', () => {
  const back = (from: number, deltaMs: number) =>
    stepTarget({ from, deltaMs, frameMs: FRAME, footage: FOOTAGE, loaded: LOADED, nowMs: NOW });
  expect(back(T0 + 22 * MIN, -5 * MIN)).toBe(T0 + 10 * MIN - FRAME);
  // One frame back from the first frame of the later footage: the end of the earlier.
  expect(back(T0 + 20 * MIN, -FRAME)).toBe(T0 + 10 * MIN - FRAME);
});

test('a step the coverage cannot judge is left as asked: outside what is loaded, before all footage, or past the last', () => {
  const base = { frameMs: FRAME, nowMs: NOW };
  expect(
    stepTarget({ ...base, from: T0, deltaMs: -2 * 60 * MIN, footage: FOOTAGE, loaded: LOADED }),
  ).toBe(T0 - 120 * MIN);
  expect(
    stepTarget({ ...base, from: T0 + MIN, deltaMs: -5 * MIN, footage: FOOTAGE, loaded: LOADED }),
  ).toBe(T0 - 4 * MIN);
  expect(
    stepTarget({
      ...base,
      from: T0 + 29 * MIN,
      deltaMs: 10 * MIN,
      footage: FOOTAGE,
      loaded: LOADED,
    }),
  ).toBe(T0 + 39 * MIN);
  expect(
    stepTarget({ ...base, from: T0 + MIN, deltaMs: 5 * MIN, footage: null, loaded: null }),
  ).toBe(T0 + 6 * MIN);
});

test('a step forward never goes past now', () => {
  const target = stepTarget({
    from: NOW - 1000,
    deltaMs: 10 * MIN,
    frameMs: FRAME,
    footage: null,
    loaded: null,
    nowMs: NOW,
  });
  expect(target).toBe(NOW);
});

test('inside footage, the next recording is the footage after this stretch; there is no previous', () => {
  const near = neighboursIn(FOOTAGE, T0 + 5 * MIN);
  expect(near).toMatchObject({ next: T0 + 20 * MIN, previous: null, inGap: false });
  expect(near.anchor).toBe(T0 + 10 * MIN);
  expect(neighboursIn(FOOTAGE, T0 + 25 * MIN).next).toBeNull();
});

test('a hole of HQ that LQ covers is inside a run: next is the real gap after it, because playback plays the hole from LQ (ruling, 2026-10-25)', () => {
  // The box's nvt: main has a hole 13:40:06.386 to 13:40:29.729, sub is whole, and main has a real gap
  // from 14:45:25 to 14:49:24.906 that sub does not cover either.
  const clock = (time: string) => new Date(`2026-10-25T${time}Z`).toISOString();
  const range = (from: string, to: string) => ({ start: clock(from), end: clock(to) });
  const coverage: Coverage = {
    drops: [],
    streams: [
      {
        role: 'main',
        ranges: [
          range('13:35:04.210', '13:40:06.386'),
          range('13:40:29.729', '14:45:25.000'),
          range('14:49:24.906', '15:00:00.000'),
        ],
      },
      {
        role: 'sub',
        ranges: [range('13:35:04.991', '14:45:30.000'), range('14:49:20.000', '15:00:00.000')],
      },
    ],
  };
  const footage = footageOf(coverage) ?? [];
  const inHole = neighboursIn(footage, Date.parse('2026-10-25T13:40:15Z'));
  expect(inHole.inGap).toBe(false);
  expect(inHole.next).toBe(Date.parse('2026-10-25T14:49:20Z'));
  // Where the player stopped (the last HQ frame): the same.
  expect(neighboursIn(footage, Date.parse('2026-10-25T13:40:04Z')).next).toBe(inHole.next);
});

test('in a gap, the next recording starts after it and the previous ends before it', () => {
  const near = neighboursIn(FOOTAGE, T0 + 15 * MIN);
  expect(near).toMatchObject({
    next: T0 + 20 * MIN,
    previous: T0 + 10 * MIN - PREVIOUS_LEAD_MS,
    previousEnd: T0 + 10 * MIN,
    inGap: true,
  });
  // After the last footage: nothing later.
  expect(neighboursIn(FOOTAGE, T0 + 40 * MIN)).toMatchObject({ next: null, inGap: true });
  // Before the first: nothing earlier.
  expect(neighboursIn(FOOTAGE, T0 - 5 * MIN)).toMatchObject({ previous: null, next: T0 });
});

test('a recording shorter than the lead is entered at its start', () => {
  const short = [span(0, 0.1), span(5, 6)];
  expect(neighboursIn(short, T0 + 3 * MIN).previous).toBe(T0);
});
