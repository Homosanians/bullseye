import { afterEach, expect, test, vi } from 'vitest';
import type { RecordedSegment } from '../api/types';
import {
  PREVIEW_LOOP_MS,
  activePreview,
  claimPreview,
  playPreview,
  previewClipOf,
  previewRate,
  releasePreview,
  resetPreviewForTests,
  type PreviewPlayerFactory,
} from './hoverPreview';

afterEach(() => {
  resetPreviewForTests();
});

const START = Date.parse('2026-10-24T11:00:00Z');
const iso = (ms: number) => new Date(ms).toISOString();

/** The item at `index`, which the test expects to be there. */
function at<T>(list: readonly T[], index: number): T {
  const item = list[index];
  if (item === undefined) throw new Error(`nothing at ${String(index)}`);
  return item;
}

test('the clip is exactly the event, from its start to its end, with no pre- or post-roll', () => {
  const clip = previewClipOf({ cameraId: 'gate', start: iso(START), end: iso(START + 5_000) }, 0);
  expect(clip).toEqual({ cameraId: 'gate', fromMs: START, toMs: START + 5_000, rate: 1 });
});

test('an event still open loops its last ten seconds up to now, at 1×', () => {
  const now = START + 60_000;
  expect(previewClipOf({ cameraId: 'gate', start: iso(START), end: null }, now)).toEqual({
    cameraId: 'gate',
    fromMs: now - PREVIEW_LOOP_MS,
    toMs: now,
    rate: 1,
  });
  // Younger than the loop: from its start.
  expect(previewClipOf({ cameraId: 'gate', start: iso(START), end: null }, START + 3_000)).toEqual({
    cameraId: 'gate',
    fromMs: START,
    toMs: START + 3_000,
    rate: 1,
  });
});

test('an event with no camera has no clip', () => {
  expect(previewClipOf({ cameraId: null, start: iso(START), end: iso(START + 1) }, 0)).toBeNull();
});

test('a long event plays at the player’s own rate that fits it in about ten seconds', () => {
  expect(previewRate(5_000)).toBe(1);
  expect(previewRate(10_000)).toBe(1);
  // 60 s / 10 s = 6: the next of the player's rates, 8× (a 7.5 s loop).
  expect(previewRate(60_000)).toBe(8);
  // 300 s / 10 s = 30: at most the fastest rate the video decodes, 16×.
  expect(previewRate(300_000)).toBe(16);
  expect(previewRate(0)).toBe(1);
});

test('one preview at a time: a second claim stops the first', () => {
  const first = vi.fn();
  const second = vi.fn();
  claimPreview('a', first);
  expect(activePreview()).toBe('a');
  claimPreview('b', second);
  expect(first).toHaveBeenCalledTimes(1);
  expect(second).not.toHaveBeenCalled();
  expect(activePreview()).toBe('b');
  // A release by one no longer showing changes nothing.
  releasePreview('a');
  expect(activePreview()).toBe('b');
  releasePreview('b');
  expect(activePreview()).toBeNull();
  expect(second).toHaveBeenCalledTimes(1);
});

/** A fake player: what it was built with, and what it was told. */
function fakePlayers() {
  const made: {
    options: Parameters<PreviewPlayerFactory>[0];
    seeks: number[];
    rate: number;
    stopped: boolean;
  }[] = [];
  const factory: PreviewPlayerFactory = (options) => {
    const player = { options, seeks: [] as number[], rate: 1, stopped: false };
    made.push(player);
    return {
      seek: (ms) => {
        player.seeks.push(ms);
        return Promise.resolve();
      },
      setRate: (rate) => {
        player.rate = rate;
      },
      stop: () => {
        player.stopped = true;
      },
    };
  };
  return { made, factory };
}

const segment = (startMs: number, durationMs: number): RecordedSegment => ({
  start: iso(startMs),
  durationMs,
  sizeBytes: 1,
  open: false,
  audio: null,
});

function fakeApi(byRole: Record<'main' | 'sub', RecordedSegment[]>) {
  const asked: { stream: string; from: string; to: string }[] = [];
  return {
    asked,
    api: {
      listSegments: (_id: string, query: { stream: 'main' | 'sub'; from: string; to: string }) => {
        asked.push(query);
        return Promise.resolve(byRole[query.stream]);
      },
      segmentUrl: (id: string, stream: string, start: string) => `/seg/${id}/${stream}/${start}`,
    },
  };
}

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

test('the preview plays the low quality stream, from the clip start, at its rate, muted', async () => {
  const { made, factory } = fakePlayers();
  const { api, asked } = fakeApi({ main: [segment(START, 60_000)], sub: [segment(START, 60_000)] });
  const video = document.createElement('video');
  const clip = { cameraId: 'gate', fromMs: START + 1_000, toMs: START + 61_000, rate: 8 };
  playPreview({ api, video, clip, onShown: vi.fn(), onGone: vi.fn(), createPlayer: factory });
  await flush();
  expect(asked[0]).toEqual({ stream: 'sub', from: iso(clip.fromMs), to: iso(clip.toMs) });
  expect(made).toHaveLength(1);
  const player = at(made, 0);
  expect(player.seeks).toEqual([clip.fromMs]);
  expect(player.rate).toBe(8);
  expect(video.muted).toBe(true);
  expect(player.options.url(segment(START, 1), undefined)).toContain('/sub/');
  expect(player.options.audio).toBeUndefined();
  expect(player.options.nextFootage).toBeUndefined();
  // The whole clip is kept behind the playhead: a loop seeks within the buffer.
  expect(player.options.limits?.keepBehindSeconds).toBeGreaterThanOrEqual(60);
});

test('a camera with no low quality footage there plays its main stream', async () => {
  const { made, factory } = fakePlayers();
  const { api } = fakeApi({ main: [segment(START, 60_000)], sub: [] });
  const clip = { cameraId: 'gate', fromMs: START, toMs: START + 5_000, rate: 1 };
  playPreview({
    api,
    video: document.createElement('video'),
    clip,
    onShown: vi.fn(),
    onGone: vi.fn(),
    createPlayer: factory,
  });
  await flush();
  expect(at(made, 0).options.url(segment(START, 1), undefined)).toContain('/main/');
});

test('the player only ever lists footage inside the clip, and loops back to its start at the end', async () => {
  const { made, factory } = fakePlayers();
  const inside = segment(START, 60_000);
  const after = segment(START + 120_000, 60_000);
  const { api } = fakeApi({ main: [], sub: [inside, after] });
  const clip = { cameraId: 'gate', fromMs: START, toMs: START + 5_000, rate: 1 };
  playPreview({
    api,
    video: document.createElement('video'),
    clip,
    onShown: vi.fn(),
    onGone: vi.fn(),
    createPlayer: factory,
  });
  await flush();
  const player = at(made, 0);
  // The player's own ten-minute window is cut to the clip.
  expect(await player.options.segments(START - 600_000, START + 600_000)).toEqual([inside]);
  expect(await player.options.segments(START + 5_000, START + 600_000)).toEqual([]);
  player.options.onTime(START + 2_000);
  expect(player.seeks).toEqual([START]);
  player.options.onTime(START + 5_000);
  expect(player.seeks).toEqual([START, START]);
  // Ticks past the end while that seek is on its way ask for no second one.
  player.options.onTime(START + 5_100);
  expect(player.seeks).toEqual([START, START]);
  await flush();
  // The recording ends before the clip does: back to the start as well.
  player.options.onState('ended');
  expect(player.seeks).toEqual([START, START, START]);
});

test('the video shows once its first frame is up; a clip that cannot play leaves the still', async () => {
  const { made, factory } = fakePlayers();
  const { api } = fakeApi({ main: [], sub: [segment(START, 60_000)] });
  const onShown = vi.fn();
  const onGone = vi.fn();
  const clip = { cameraId: 'gate', fromMs: START, toMs: START + 5_000, rate: 1 };
  playPreview({
    api,
    video: document.createElement('video'),
    clip,
    onShown,
    onGone,
    createPlayer: factory,
  });
  await flush();
  const player = at(made, 0);
  // Built holding the still: the first frame lets it go.
  expect(player.options.holdingPicture).toBe(true);
  expect(onShown).not.toHaveBeenCalled();
  player.options.holdPicture?.(false);
  expect(onShown).toHaveBeenCalledTimes(1);
  player.options.onState('failed');
  expect(onGone).toHaveBeenCalledTimes(1);
  expect(player.stopped).toBe(true);
});

test('no footage at all in the clip builds no player and leaves the still', async () => {
  const { made, factory } = fakePlayers();
  const { api } = fakeApi({ main: [], sub: [] });
  const onGone = vi.fn();
  playPreview({
    api,
    video: document.createElement('video'),
    clip: { cameraId: 'gate', fromMs: START, toMs: START + 5_000, rate: 1 },
    onShown: vi.fn(),
    onGone,
    createPlayer: factory,
  });
  await flush();
  expect(made).toHaveLength(0);
  expect(onGone).toHaveBeenCalledTimes(1);
});

test('stopping frees the player at once, and one stopped before its listing builds none', async () => {
  const { made, factory } = fakePlayers();
  const { api } = fakeApi({ main: [], sub: [segment(START, 60_000)] });
  const clip = { cameraId: 'gate', fromMs: START, toMs: START + 5_000, rate: 1 };
  const early = playPreview({
    api,
    video: document.createElement('video'),
    clip,
    onShown: vi.fn(),
    onGone: vi.fn(),
    createPlayer: factory,
  });
  early.stop();
  await flush();
  expect(made).toHaveLength(0);

  const late = playPreview({
    api,
    video: document.createElement('video'),
    clip,
    onShown: vi.fn(),
    onGone: vi.fn(),
    createPlayer: factory,
  });
  await flush();
  late.stop();
  expect(at(made, 0).stopped).toBe(true);
});
