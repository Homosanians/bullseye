import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import type { RecordedSegment } from '../api/types';
import { FakeVideo, fakeSourceClass, recordedFile } from './fakes';
import {
  AHEAD_SECONDS,
  FETCH_ATTEMPTS,
  FOLLOW_POLL_MS,
  FOLLOW_POLLS,
  KEEP_BEHIND_SECONDS,
  RecordedPlayer,
  RecordingFetchError,
  TICK_MS,
  TRIM_SLACK_SECONDS,
  fetchWhole,
  type FetchBytesInit,
  type PlaybackNote,
  type PlaybackState,
} from './recordedPlayer';

const T0 = Date.parse('2026-10-13T08:00:00.000Z');
const SECOND = 1000;

const segment = (offsetSeconds: number, seconds = 60, open = false): RecordedSegment => ({
  start: new Date(T0 + offsetSeconds * SECOND).toISOString(),
  durationMs: seconds * SECOND,
  sizeBytes: 1000,
  open,
});

/** What each file stretches over, in its own seconds, for the stand-in buffer. */
const spans = new WeakMap<ArrayBuffer, [number, number]>();

/** A recorded file of `seconds`, with a keyframe (a fragment) every `gop` seconds. */
function file(seconds: number, gop = 2, from = 0, withInit = true): ArrayBuffer {
  const starts: number[] = [];
  for (let at = from; at < seconds - 1e-9; at += gop) starts.push(at);
  const bytes = recordedFile(starts, { withInit });
  spans.set(bytes, [from, seconds]);
  return bytes;
}

type Answer = ArrayBuffer | RecordingFetchError | Error | Promise<ArrayBuffer>;

let revoke: MockInstance<typeof URL.revokeObjectURL>;
let attach: MockInstance<typeof URL.createObjectURL>;

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(T0 + 3_600_000);
  attach = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:recording');
  revoke = vi.spyOn(URL, 'revokeObjectURL').mockReturnValue(undefined);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

function setup(
  footage: RecordedSegment[],
  options: {
    answer?: (start: number, init: FetchBytesInit) => Answer;
    supported?: (type: string) => boolean;
    nextFootage?: (afterMs: number) => Promise<number | null>;
  } = {},
) {
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass(options.supported);
  const states: PlaybackState[] = [];
  const details: (string | undefined)[] = [];
  const notes: PlaybackNote[] = [];
  const times: number[] = [];
  const fetched: { start: number; from: number | undefined; signal: AbortSignal }[] = [];
  const listed: [number, number][] = [];
  const sessionLost = vi.fn();
  const answer =
    options.answer ??
    ((start: number) => {
      const item = footage.find((candidate) => Date.parse(candidate.start) === start);
      return item ? file(item.durationMs / SECOND) : new RecordingFetchError(404);
    });

  const player = new RecordedPlayer({
    video,
    mediaSource: Source,
    segments: (fromMs, toMs) => {
      listed.push([fromMs, toMs]);
      return Promise.resolve(
        footage.filter(
          (item) =>
            Date.parse(item.start) < toMs && Date.parse(item.start) + item.durationMs > fromMs,
        ),
      );
    },
    nextFootage: options.nextFootage,
    url: (item) => String(Date.parse(item.start)),
    fetchBytes: (url, init) => {
      fetched.push({ start: Number(url), from: init.from, signal: init.signal });
      const result = answer(Number(url), init);
      if (result instanceof Error) return Promise.reject(result);
      return Promise.resolve(result);
    },
    onState: (state, detail) => {
      states.push(state);
      details.push(detail);
    },
    onTime: (time) => times.push(time),
    onNote: (note) => notes.push(note),
    onSessionLost: sessionLost,
  });

  const source = () => made.at(-1);
  const buffer = () => source()?.buffer;

  /** Lets every promise, open source and buffer operation run, until nothing moves. */
  async function settle() {
    for (let round = 0; round < 50; round++) {
      await vi.advanceTimersByTimeAsync(0);
      let moved = false;
      for (const each of made) {
        // A source opens once it is attached to the video, as in a browser.
        const attached = attach.mock.calls.some(([object]) => object === (each as unknown));
        if (each.readyState === 'closed' && attached) {
          each.open();
          moved = true;
        }
        if (each.buffer.complete((bytes) => spans.get(bytes) ?? null)) moved = true;
      }
      if (!moved) {
        await vi.advanceTimersByTimeAsync(0);
        if (!made.some((each) => each.buffer.updating)) return;
      }
    }
  }

  /** Playback moving on by `seconds` (in steps of a tick), with the player's ticks in between. */
  async function playFor(seconds: number) {
    for (let done = 0; done < seconds; done += TICK_MS / SECOND) {
      if (!video.paused) video.playTo(video.currentTime + TICK_MS / SECOND);
      await vi.advanceTimersByTimeAsync(TICK_MS);
      await settle();
    }
  }

  const ranges = () => buffer()?.ranges ?? [];
  const wall = () => (player.timeMs === null ? null : player.timeMs - T0);

  return {
    player,
    video,
    made,
    source,
    buffer,
    ranges,
    states,
    details,
    notes,
    times,
    fetched,
    listed,
    sessionLost,
    settle,
    playFor,
    wall,
  };
}

const HOUR_OF_FOOTAGE = Array.from({ length: 60 }, (_, index) => segment(index * 60));

test('a click inside the footage plays its file from that moment', async () => {
  const box = setup(HOUR_OF_FOOTAGE);

  void box.player.seek(T0 + 90 * SECOND);
  await box.settle();

  expect(box.states).toEqual(['loading', 'playing']);
  expect(box.fetched.map((item) => item.start)).toEqual([T0 + 60 * SECOND]);
  // The file that holds the moment is the origin of the player's timeline.
  expect(box.buffer()?.timestampOffset).toBe(0);
  expect(box.video.currentTime).toBe(30);
  expect(box.video.paused).toBe(false);
  expect(box.wall()).toBe(90 * SECOND);
  expect(box.times.at(-1)).toBe(T0 + 90 * SECOND);
  expect(box.source()?.mimes).toEqual(['video/mp4; codecs="avc1.64001F"']);
});

test('the next file is placed by its start and fetched before the playhead needs it, with no jump at the join', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 90 * SECOND);
  await box.settle();

  await box.playFor(30 - AHEAD_SECONDS - 1);
  expect(box.fetched).toHaveLength(1);
  await box.playFor(2);
  expect(box.fetched.map((item) => item.start - T0)).toEqual([60 * SECOND, 120 * SECOND]);
  expect(box.buffer()?.timestampOffset).toBe(60);
  expect(box.ranges()).toEqual([[0, 120]]);

  // Across the join the playhead only ever moved by playing: the one seek is the first.
  await box.playFor(20);
  expect(box.video.seeks).toEqual([30]);
  expect(box.wall()).toBeGreaterThan(120 * SECOND);
  expect(box.notes).toEqual([]);
  expect(box.states.at(-1)).toBe('playing');
});

test('a hole in the footage during playback is skipped to the next footage, and said', async () => {
  const box = setup([segment(0), segment(60), segment(480), segment(540)]);
  void box.player.seek(T0 + 100 * SECOND);
  await box.settle();
  await box.playFor(25);

  // The second stretch is placed by the clock: seven minutes after the first began.
  expect(box.ranges()).toContainEqual([420, 480]);
  expect(box.notes).toEqual([
    { kind: 'skipped', fromMs: T0 + 120 * SECOND, toMs: T0 + 480 * SECOND },
  ]);
  expect(box.wall()).toBeGreaterThanOrEqual(480 * SECOND);
  expect(box.video.seeks).toEqual([40, 420]);
  expect(box.states.at(-1)).toBe('playing');
});

test('a hole longer than one listing is crossed by asking where the footage goes on', async () => {
  const later = 3 * 3600;
  const nextFootage = vi.fn((afterMs: number) =>
    Promise.resolve(afterMs < T0 + later * SECOND ? T0 + later * SECOND : null),
  );
  const box = setup([segment(0), segment(later), segment(later + 60)], { nextFootage });
  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(12);

  expect(nextFootage).toHaveBeenCalledWith(T0 + 60 * SECOND);
  expect(box.notes).toEqual([
    { kind: 'skipped', fromMs: T0 + 60 * SECOND, toMs: T0 + later * SECOND },
  ]);
  expect(box.wall()).toBeGreaterThanOrEqual(later * SECOND);
});

test('a moment already in the buffer is reached by moving the playhead, without fetching', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();

  await box.player.seek(T0 + 100 * SECOND);
  await box.player.seek(T0 + 62 * SECOND);

  expect(box.fetched).toHaveLength(1);
  expect(box.made).toHaveLength(1);
  expect(box.video.seeks).toEqual([10, 40, 2]);
  expect(box.states).toEqual(['loading', 'playing', 'playing', 'playing']);
});

test('a seek while another still loads: the last one wins, and the earlier request is aborted', async () => {
  let release: (bytes: ArrayBuffer) => void = () => undefined;
  const slow = new Promise<ArrayBuffer>((resolve) => {
    release = resolve;
  });
  const box = setup(HOUR_OF_FOOTAGE, {
    answer: (start) => (start === T0 ? slow : file(60)),
  });

  void box.player.seek(T0 + 10 * SECOND);
  await box.settle();
  void box.player.seek(T0 + 1800 * SECOND);
  await box.settle();
  release(file(60));
  await box.settle();

  expect(box.fetched[0]?.signal.aborted).toBe(true);
  expect(box.fetched[1]?.signal.aborted).toBe(false);
  // The first media source was released; only the second has anything appended.
  expect(box.made).toHaveLength(2);
  expect(box.made[0]?.buffer.appended).toEqual([]);
  expect(box.made[0]?.mimes).toEqual([]);
  expect(box.wall()).toBe(1800 * SECOND);
  expect(box.states.at(-1)).toBe('playing');
});

test('a file that retention removed after the list was read is a hole, not an error', async () => {
  const box = setup(HOUR_OF_FOOTAGE, {
    answer: (start) => (start === T0 + 60 * SECOND ? new RecordingFetchError(404) : file(60)),
  });

  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();

  expect(box.notes).toEqual([
    { kind: 'removed', fromMs: T0 + 60 * SECOND, toMs: T0 + 120 * SECOND },
  ]);
  expect(box.states).toEqual(['loading', 'playing']);
  // Played from the next file that is there.
  expect(box.wall()).toBe(120 * SECOND);
});

test('a lost session stops playback and tells the app', async () => {
  const box = setup(HOUR_OF_FOOTAGE, { answer: () => new RecordingFetchError(401) });

  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();

  expect(box.sessionLost).toHaveBeenCalledTimes(1);
  expect(box.states).toEqual(['loading', 'failed']);
  expect(box.details.at(-1)).toMatch(/session has ended/);
  expect(box.fetched).toHaveLength(1);
});

test('a failing fetch is tried again a bounded number of times with growing waits', async () => {
  let failures = 2;
  const box = setup(HOUR_OF_FOOTAGE, {
    answer: () => (failures-- > 0 ? new RecordingFetchError(503) : file(60)),
  });

  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();
  expect(box.fetched).toHaveLength(1);
  await vi.advanceTimersByTimeAsync(999);
  expect(box.fetched).toHaveLength(1);
  await vi.advanceTimersByTimeAsync(1);
  expect(box.fetched).toHaveLength(2);
  await vi.advanceTimersByTimeAsync(2000);
  await box.settle();
  expect(box.fetched).toHaveLength(3);
  expect(box.states).toEqual(['loading', 'playing']);
});

test('a fetch that keeps failing ends in a failure that says why, after its attempts', async () => {
  const box = setup(HOUR_OF_FOOTAGE, { answer: () => new TypeError('Failed to fetch') });

  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();
  await vi.advanceTimersByTimeAsync(10_000);
  await box.settle();

  expect(box.fetched).toHaveLength(FETCH_ATTEMPTS);
  expect(box.states).toEqual(['loading', 'failed']);
  expect(box.details.at(-1)).toBe('Failed to fetch');
  expect(vi.getTimerCount()).toBe(0);
});

test('a request the server refuses outright is not tried again', async () => {
  const box = setup(HOUR_OF_FOOTAGE, { answer: () => new RecordingFetchError(400) });

  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();
  await vi.advanceTimersByTimeAsync(10_000);

  expect(box.fetched).toHaveLength(1);
  expect(box.states).toEqual(['loading', 'failed']);
});

test('in long playback the buffer stays short, and is only cut just before a keyframe', async () => {
  // A camera with a keyframe every ten seconds.
  const box = setup(HOUR_OF_FOOTAGE, { answer: () => file(60, 10) });
  void box.player.seek(T0 + 5 * SECOND);
  await box.settle();

  let longest = 0;
  for (let minute = 0; minute < 8; minute++) {
    await box.playFor(60);
    const [first] = box.ranges();
    if (first) longest = Math.max(longest, first[1] - first[0]);
  }

  expect(box.wall()).toBeGreaterThan(8 * 60 * SECOND);
  // Behind the playhead: what is kept and one removal's slack and a group; ahead: one file.
  expect(longest).toBeLessThanOrEqual(
    KEEP_BEHIND_SECONDS + TRIM_SLACK_SECONDS + 10 + 60 + AHEAD_SECONDS,
  );
  const removed = box.buffer()?.removed ?? [];
  expect(removed.length).toBeGreaterThan(3);
  for (const [, end] of removed) {
    // Keyframes are every ten seconds from the origin: each removal ends a millisecond before one.
    expect(Math.round((end + 0.001) * 1000) % 10_000).toBe(0);
  }
  expect(box.ranges()[0]?.[0]).toBeGreaterThan(
    box.video.currentTime - KEEP_BEHIND_SECONDS - TRIM_SLACK_SECONDS - 10,
  );
});

test('caught up with the segment being written, the rest of it is asked for by range until nothing more comes', async () => {
  let grown = 12;
  const box = setup([segment(0), segment(60, 12, true)], {
    answer: (start, init) => {
      if (start === T0) return file(60);
      const from = init.from ?? 0;
      if (from === 0) return file(12);
      if (grown >= 20) return new ArrayBuffer(0);
      grown = 20;
      return file(20, 2, 12, false);
    },
  });

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(20);
  expect(box.ranges().at(-1)?.[1]).toBe(80);
  expect(box.ranges()).toHaveLength(1);
  const tail = box.fetched.find((item) => item.from !== undefined);
  expect(tail?.start).toBe(T0 + 60 * SECOND);
  expect(tail?.from).toBeGreaterThan(0);

  await box.playFor(10);
  expect(box.states).toContain('caughtUp');
  expect(box.video.currentTime).toBeLessThanOrEqual(80);
  const asked = box.fetched.length;
  await box.playFor((FOLLOW_POLL_MS / SECOND) * FOLLOW_POLLS + 2);
  expect(box.fetched.length - asked).toBeLessThanOrEqual(FOLLOW_POLLS);
  expect(box.states.at(-1)).toBe('ended');
});

test('a click before the oldest footage plays from the oldest, and says so', async () => {
  const box = setup([segment(300), segment(360)]);

  void box.player.seek(T0);
  await box.settle();

  expect(box.notes).toEqual([{ kind: 'later', askedMs: T0, atMs: T0 + 300 * SECOND }]);
  expect(box.wall()).toBe(300 * SECOND);
});

test('a click after the last footage plays nothing', async () => {
  const box = setup([segment(0)]);

  void box.player.seek(T0 + 600 * SECOND);
  await box.settle();

  expect(box.states).toEqual(['loading', 'nothing']);
  expect(box.made).toHaveLength(0);
});

test('a codec this browser cannot play is named, and nothing is appended', async () => {
  const box = setup(HOUR_OF_FOOTAGE, { supported: () => false });

  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();

  expect(box.states).toEqual(['loading', 'unsupported']);
  expect(box.details.at(-1)).toBe('avc1.64001F');
  expect(box.buffer()?.appended ?? []).toEqual([]);
});

test('pause holds the picture and play goes on from it', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();

  box.player.pause();
  await box.playFor(5);
  expect(box.video.paused).toBe(true);
  expect(box.wall()).toBe(70 * SECOND);
  expect(box.states.at(-1)).toBe('paused');

  box.player.resume();
  await box.playFor(2);
  expect(box.video.paused).toBe(false);
  expect(box.states.at(-1)).toBe('playing');

  // A seek while paused shows the moment and stays paused.
  box.player.pause();
  void box.player.seek(T0 + 600 * SECOND);
  await box.settle();
  expect(box.video.paused).toBe(true);
  expect(box.wall()).toBe(600 * SECOND);
  expect(box.states.at(-1)).toBe('paused');
});

test('a hold for a moment without footage is not a pause: the next seek plays', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();

  box.player.hold();
  const times = box.times.length;
  await box.playFor(2);
  expect(box.video.paused).toBe(true);
  // While held the player does not move the screen's time back to its picture.
  expect(box.times).toHaveLength(times);
  expect(box.player.paused).toBe(false);

  void box.player.seek(T0 + 80 * SECOND);
  await box.settle();
  expect(box.video.paused).toBe(false);
  expect(box.states.at(-1)).toBe('playing');

  box.player.hold();
  void box.player.seek(T0 + 900 * SECOND);
  await box.settle();
  expect(box.video.paused).toBe(false);
  expect(box.wall()).toBe(900 * SECOND);
});

test('after a failure a seek into what was buffered starts over, it does not pretend to play', async () => {
  let fail = false;
  const box = setup(HOUR_OF_FOOTAGE, {
    answer: () => (fail ? new RecordingFetchError(400) : file(60)),
  });
  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();
  fail = true;
  await box.playFor(AHEAD_SECONDS + 25);
  expect(box.states.at(-1)).toBe('failed');

  fail = false;
  void box.player.seek(T0 + 100 * SECOND);
  await box.settle();
  expect(box.made).toHaveLength(2);
  expect(box.states.slice(-2)).toEqual(['loading', 'playing']);
});

test('stopping aborts the request in flight, releases the media source and leaves no timer', async () => {
  const box = setup(HOUR_OF_FOOTAGE, {
    answer: (start) =>
      start === T0 + 120 * SECOND ? new Promise<ArrayBuffer>(() => undefined) : file(60),
  });
  void box.player.seek(T0 + 100 * SECOND);
  await box.settle();
  await box.playFor(5);
  expect(box.fetched).toHaveLength(2);

  box.player.stop();
  box.player.stop();

  expect(box.fetched[1]?.signal.aborted).toBe(true);
  expect(revoke).toHaveBeenCalledTimes(1);
  expect(box.video.src).toBe('');
  expect(vi.getTimerCount()).toBe(0);
  const said = box.states.length;
  await box.playFor(5);
  expect(box.states).toHaveLength(said);
});

test('a hidden tab lets go of everything, and plays on from the same moment when it is back', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 100 * SECOND);
  await box.settle();
  await box.playFor(4);
  const moment = box.wall();

  box.player.suspend();
  expect(revoke).toHaveBeenCalledTimes(1);
  expect(vi.getTimerCount()).toBe(0);

  box.player.wake();
  await box.settle();
  expect(box.made).toHaveLength(2);
  expect(box.wall()).toBe(moment);
  expect(box.states.at(-1)).toBe('playing');
});

test('the browser fetch asks for the rest of a growing file by range, and copes with a server that ignores it', async () => {
  const whole = new Uint8Array([1, 2, 3, 4, 5]).buffer;
  const fetchMock = vi.spyOn(globalThis, 'fetch');
  const signal = new AbortController().signal;

  fetchMock.mockResolvedValueOnce(new Response(whole, { status: 200 }));
  expect(new Uint8Array(await fetchWhole('a.mp4', { signal }))).toEqual(
    new Uint8Array([1, 2, 3, 4, 5]),
  );
  expect(fetchMock.mock.calls[0]?.[1]?.headers).toEqual({ Accept: 'video/mp4' });

  fetchMock.mockResolvedValueOnce(new Response(new Uint8Array([4, 5]), { status: 206 }));
  expect(new Uint8Array(await fetchWhole('a.mp4', { signal, from: 3 }))).toEqual(
    new Uint8Array([4, 5]),
  );
  expect(fetchMock.mock.calls[1]?.[1]?.headers).toEqual({ Accept: 'video/mp4', Range: 'bytes=3-' });

  fetchMock.mockResolvedValueOnce(new Response(whole, { status: 200 }));
  expect(new Uint8Array(await fetchWhole('a.mp4', { signal, from: 3 }))).toEqual(
    new Uint8Array([4, 5]),
  );

  fetchMock.mockResolvedValueOnce(new Response(null, { status: 416 }));
  expect((await fetchWhole('a.mp4', { signal, from: 5 })).byteLength).toBe(0);

  fetchMock.mockResolvedValueOnce(new Response(null, { status: 404 }));
  await expect(fetchWhole('a.mp4', { signal })).rejects.toMatchObject({ status: 404 });
});
