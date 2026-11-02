import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import type { RecordedSegment } from '../api/types';
import { FIRST_FRAME_SLOW_MS } from './firstFrame';
import { PREVIEW_SLOW_MS } from './previewSeeker';
import { FakeVideo, fakeSourceClass, pieceSpan, recordedFile } from './fakes';
import {
  AHEAD_SECONDS,
  aheadSecondsAt,
  FETCH_ATTEMPTS,
  FOLLOW_POLL_MS,
  FOLLOW_POLLS,
  KEEP_BEHIND_SECONDS,
  MIN_BEHIND_SECONDS,
  RecordedPlayer,
  RecordingFetchError,
  snapToKeyframe,
  PREVIEW_SEEKED_TIMEOUT_MS,
  TICK_MS,
  TRIM_SLACK_SECONDS,
  fetchWhole,
  type ByteStream,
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
  audio: null,
});

/**
 * A recorded file of `seconds`, with a keyframe (a fragment) every `gop` seconds; from `from`
 * on only, without its init segment, for the tail of a growing file. `pictureBytes` makes each
 * fragment that much bigger.
 */
function file(seconds: number, gop = 2, from = 0, withInit = true, pictureBytes = 0): ArrayBuffer {
  const starts: number[] = [];
  for (let at = from; at < seconds - 1e-9; at += gop) starts.push(at);
  return recordedFile(starts, { withInit, endSeconds: seconds, pictureBytes });
}

type Answer = ArrayBuffer | RecordingFetchError | Error | Promise<ArrayBuffer | ByteStream>;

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
    listing?: (fromMs: number, toMs: number) => Promise<RecordedSegment[]>;
    limits?: { bufferBytes?: number; inHandBytes?: number };
    holdPicture?: (on: boolean) => void;
    holdingPicture?: boolean;
    onNote?: (note: PlaybackNote) => void;
  } = {},
) {
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass(options.supported);
  const states: PlaybackState[] = [];
  const details: (string | undefined)[] = [];
  const notes: PlaybackNote[] = [];
  const diagnostics: string[] = [];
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
      if (options.listing) return options.listing(fromMs, toMs);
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
    onNote: (note) => {
      notes.push(note);
      options.onNote?.(note);
    },
    onDiagnostic: (line) => diagnostics.push(line),
    onSessionLost: sessionLost,
    limits: options.limits,
    holdPicture: options.holdPicture,
    holdingPicture: options.holdingPicture,
  });

  const source = () => made.at(-1);
  const buffer = () => source()?.buffer;

  /** Lets every promise, open source and buffer operation run, until nothing moves. */
  async function settle() {
    for (let round = 0; round < 1000; round++) {
      await vi.advanceTimersByTimeAsync(0);
      let moved = false;
      for (const each of made) {
        // A source opens once it is attached to the video, as in a browser.
        const attached = attach.mock.calls.some(([object]) => object === (each as unknown));
        if (each.readyState === 'closed' && attached) {
          each.open();
          moved = true;
        }
        if (each.buffer.complete((bytes) => pieceSpan(bytes))) moved = true;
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
    diagnostics,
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

test('the speed set is the speed of every run: a new source starts at 1 and the player sets it again', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  box.player.setRate(2);
  expect(box.player.speed).toBe(2);

  void box.player.seek(T0 + 90 * SECOND);
  await box.settle();
  expect(box.video.playbackRate).toBe(2);

  // A browser puts the speed back to its default when it loads a new source.
  box.video.playbackRate = 1;
  void box.player.seek(T0 + 30 * 60 * SECOND);
  await box.settle();

  expect(box.video.playbackRate).toBe(2);
  box.player.setRate(4);
  expect(box.video.playbackRate).toBe(4);
});

test('a speed above 16× plays the video at 16×, which is all a browser takes, and never throws', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  expect(() => {
    box.video.playbackRate = 32;
  }).toThrow();
  box.player.setRate(64);
  expect(box.player.speed).toBe(64);
  expect(box.video.playbackRate).toBe(16);

  void box.player.seek(T0 + 90 * SECOND);
  await box.settle();
  expect(box.video.playbackRate).toBe(16);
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
  // One stretch across the join, and only so far ahead: the file goes in piece by piece.
  expect(box.ranges()).toHaveLength(1);
  const [stretch] = box.ranges();
  expect(stretch?.[1]).toBeGreaterThan(60);
  expect((stretch?.[1] ?? 0) - box.video.currentTime).toBeLessThanOrEqual(AHEAD_SECONDS + 2);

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
  expect(box.ranges().some(([start]) => start === 420)).toBe(true);
  expect(box.notes).toEqual([
    { kind: 'skipped', fromMs: T0 + 120 * SECOND, toMs: T0 + 480 * SECOND },
  ]);
  expect(box.wall()).toBeGreaterThanOrEqual(480 * SECOND);
  expect(box.video.seeks).toEqual([40, 420]);
  expect(box.states.at(-1)).toBe('playing');
});

/**
 * Playback as Chrome does it: a playing video stops where the last buffered frame of its range
 * begins. `lastFrame` is how long that frame is for the range ending at `edge` (seconds).
 */
async function playLikeChrome(
  box: ReturnType<typeof setup>,
  seconds: number,
  lastFrame: (edge: number) => number,
) {
  for (let done = 0; done < seconds; done += TICK_MS / SECOND) {
    const at = box.video.currentTime;
    const range = box.ranges().find(([start, end]) => start <= at + 1e-6 && at < end);
    if (range) box.video.advance(TICK_MS / SECOND, range[1], lastFrame(range[1]));
    await vi.advanceTimersByTimeAsync(TICK_MS);
    await box.settle();
  }
}

test('the picture stopped on a last frame that lasts to the end of its file, before a hole, is moved on over the hole and the hole is told from the end of the file', async () => {
  // The camera went quiet 2.4 s before the file ended: its last frame is that long, so a video
  // stops 2.4 s short of the buffered end, which is more than the tick's reach for the end.
  const box = setup([segment(0, 55), segment(78.3, 61.6)]);
  void box.player.seek(T0 + 30 * SECOND);
  await box.settle();
  await playLikeChrome(box, 40, (edge) => (edge === 55 ? 2.4 : 0.04));

  expect(box.notes).toEqual([
    { kind: 'skipped', fromMs: T0 + 55 * SECOND, toMs: T0 + 78.3 * SECOND },
  ]);
  expect(box.wall()).toBeGreaterThanOrEqual(78.3 * SECOND);
  expect(box.states.at(-1)).toBe('playing');
});

test('a player that is stopped from inside the note of a jump writes nothing more to the video', async () => {
  // The screen answers a skip by playing the hole in the other quality on the same video.
  const box: ReturnType<typeof setup> = setup([segment(0, 55), segment(78.3, 61.6)], {
    onNote: () => {
      box.player.stop();
    },
  });
  void box.player.seek(T0 + 30 * SECOND);
  await box.settle();
  const before = box.video.seeks.length;
  await playLikeChrome(box, 40, (edge) => (edge === 55 ? 2.4 : 0.04));

  expect(box.notes).toHaveLength(1);
  expect(box.video.seeks.length).toBe(before);
});

test('a video that has data to play (readyState 4) but has not moved is not moved on', async () => {
  const box = setup([segment(0, 55), segment(78.3, 61.6)]);
  void box.player.seek(T0 + 30 * SECOND);
  await box.settle();
  await playLikeChrome(box, 22, (edge) => (edge === 55 ? 2.4 : 0.04));
  box.video.readyState = 4;
  const before = box.video.seeks.length;
  await playLikeChrome(box, 10, (edge) => (edge === 55 ? 2.4 : 0.04));

  expect(box.notes).toEqual([]);
  expect(box.video.seeks.length).toBe(before);
});

test('a decoder stall of 1.5 s 20 s before the end of the range, with a later range buffered, is not moved over', async () => {
  const box = setup([segment(0, 55), segment(78.3, 61.6)]);
  void box.player.seek(T0 + 30 * SECOND);
  await box.settle();
  await playLikeChrome(box, 8, (edge) => (edge === 55 ? 2.4 : 0.04));
  expect(box.ranges()).toHaveLength(2);
  // The picture stands still for 1.5 s while the video is playing.
  for (let step = 0; step < 6; step += 1) {
    await vi.advanceTimersByTimeAsync(TICK_MS);
    await box.settle();
  }
  expect(box.notes).toEqual([]);
  await playLikeChrome(box, 3, (edge) => (edge === 55 ? 2.4 : 0.04));
  expect(box.notes).toEqual([]);
  expect(box.video.currentTime).toBeLessThan(55);
  expect(box.diagnostics).toEqual([]);
});

test('a long hold does not count as time stood still: the first tick after it moves nothing', async () => {
  const box = setup([segment(0, 55), segment(78.3, 61.6)]);
  void box.player.seek(T0 + 30 * SECOND);
  await box.settle();
  await playLikeChrome(box, 8, (edge) => (edge === 55 ? 2.4 : 0.04));
  // The next file is buffered by now, 17 s ahead of the playhead; it is playing, not stuck.
  expect(box.ranges()).toHaveLength(2);
  expect(box.notes).toEqual([]);
  box.player.hold();
  await vi.advanceTimersByTimeAsync(10_000);
  box.player.resume();
  await playLikeChrome(box, 0.25, (edge) => (edge === 55 ? 2.4 : 0.04));

  expect(box.notes).toEqual([]);

  await playLikeChrome(box, 30, (edge) => (edge === 55 ? 2.4 : 0.04));
  expect(box.notes).toEqual([
    { kind: 'skipped', fromMs: T0 + 55 * SECOND, toMs: T0 + 78.3 * SECOND },
  ]);
  expect(box.diagnostics).toHaveLength(1);
  expect(box.diagnostics[0]).toContain('stretch ends 55.000 s, next starts 78.300 s');
});

test('a video that has not moved for a second in the middle of a file, with nothing later buffered, is not moved', async () => {
  const box = setup([segment(0, 55), segment(78.3, 61.6)], {
    answer: (start) => (start === T0 ? file(55) : new Promise<ArrayBuffer>(() => undefined)),
  });
  void box.player.seek(T0 + 30 * SECOND);
  await box.settle();
  await playLikeChrome(box, 5, () => 0.04);
  const before = box.video.seeks.length;
  await playLikeChrome(box, 30, () => 0.04);

  expect(box.notes).toEqual([]);
  expect(box.video.seeks.length).toBe(before);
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

test('next footage that is gone when listed is asked once more from there, and playback goes on', async () => {
  // The first answer names footage retention has removed since (an hour on); asked from there,
  // the footage goes on at three hours.
  const gone = 3600;
  const later = 3 * 3600;
  const nextFootage = vi.fn((afterMs: number) =>
    Promise.resolve(afterMs < T0 + gone * SECOND ? T0 + gone * SECOND : T0 + later * SECOND),
  );
  const box = setup([segment(0), segment(later), segment(later + 60)], { nextFootage });
  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(12);

  expect(nextFootage.mock.calls.map(([at]) => (at - T0) / SECOND)).toEqual([60, gone]);
  expect(box.wall()).toBeGreaterThanOrEqual(later * SECOND);
});

test('a seek into a hole whose next footage is gone asks once more, and never a third time', async () => {
  const nextFootage = vi.fn((afterMs: number) => Promise.resolve(afterMs + 3600 * SECOND));
  const box = setup([segment(0)], { nextFootage });
  void box.player.seek(T0 + 3000 * SECOND);
  await box.settle();

  expect(nextFootage).toHaveBeenCalledTimes(2);
  expect(box.states.at(-1)).toBe('nothing');
});

test('a moment already in the buffer is reached by moving the playhead, without fetching', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 70 * SECOND);
  await box.settle();

  await box.player.seek(T0 + 85 * SECOND);
  await box.player.seek(T0 + 72 * SECOND);

  expect(box.fetched).toHaveLength(1);
  expect(box.made).toHaveLength(1);
  expect(box.video.seeks).toEqual([10, 25, 12]);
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

test('a file removed during playback is told once, as removed, and not again as a hole', async () => {
  const box = setup(HOUR_OF_FOOTAGE, {
    answer: (start) => (start === T0 + 60 * SECOND ? new RecordingFetchError(404) : file(60)),
  });
  void box.player.seek(T0 + 30 * SECOND);
  await box.settle();
  await box.playFor(40);

  expect(box.notes).toEqual([
    { kind: 'removed', fromMs: T0 + 60 * SECOND, toMs: T0 + 120 * SECOND },
  ]);
  expect(box.wall()).toBeGreaterThan(120 * SECOND);
  expect(box.states.at(-1)).toBe('playing');
});

test('a stream of high bitrate stays under the buffer’s byte limit: files go in a piece at a time', async () => {
  // About 3 MB a file, and a buffer that refuses more than 4 MB, as Chrome does at about 150 MB.
  const big = () => file(60, 2, 0, true, 100_000);
  const box = setup(HOUR_OF_FOOTAGE, { answer: big });
  void box.player.seek(T0 + 30 * SECOND);
  await vi.advanceTimersByTimeAsync(0);
  const buffer = box.buffer();
  if (!buffer) throw new Error('no buffer');
  buffer.quotaBytes = 4_000_000;
  expect(big().byteLength).toBeGreaterThan(3_000_000);
  await box.settle();
  await box.playFor(300);

  expect(box.wall()).toBeGreaterThan(320 * SECOND);
  expect(box.states).not.toContain('failed');
  expect(buffer.quotaRefusals).toBe(0);
  expect(buffer.peakBytes).toBeLessThan(4_000_000);
  // Behind, what is kept and a removal's slack; ahead, the bound and one piece.
  const [first] = box.ranges();
  expect(box.video.currentTime - (first?.[0] ?? 0)).toBeLessThanOrEqual(
    KEEP_BEHIND_SECONDS + TRIM_SLACK_SECONDS + 2,
  );
  expect((box.ranges().at(-1)?.[1] ?? 0) - box.video.currentTime).toBeLessThanOrEqual(
    AHEAD_SECONDS + 2,
  );
});

test('over its byte budget the player keeps less behind and waits to append, never past the buffer’s limit', async () => {
  // Files of about 3 MB a minute; a budget of 1.5 MB, a buffer that refuses more than 2 MB.
  const big = () => file(60, 2, 0, true, 100_000);
  const box = setup(HOUR_OF_FOOTAGE, { answer: big, limits: { bufferBytes: 1_500_000 } });
  void box.player.seek(T0 + 30 * SECOND);
  await vi.advanceTimersByTimeAsync(0);
  const buffer = box.buffer();
  if (!buffer) throw new Error('no buffer');
  buffer.quotaBytes = 2_000_000;
  await box.settle();
  await box.playFor(200);

  expect(box.wall()).toBeGreaterThan(220 * SECOND);
  expect(box.states).not.toContain('failed');
  expect(buffer.quotaRefusals).toBe(0);
  expect(buffer.peakBytes).toBeLessThanOrEqual(1_500_000 + 110_000);
  const [first] = box.ranges();
  // Less than KEEP_BEHIND_SECONDS is kept, but never less than MIN_BEHIND_SECONDS and a group.
  expect(box.video.currentTime - (first?.[0] ?? 0)).toBeLessThan(KEEP_BEHIND_SECONDS);
  expect(box.video.currentTime - (first?.[0] ?? 0)).toBeGreaterThanOrEqual(MIN_BEHIND_SECONDS - 2);
});

test('the network waits while enough is in hand: a long file is not read into memory whole', async () => {
  const whole = new Uint8Array(file(60, 2, 0, true, 100_000));
  let reads = 0;
  const chunk = 50_000;
  const stream: ByteStream = {
    read: () => {
      const at = reads * chunk;
      reads += 1;
      return Promise.resolve(at < whole.length ? whole.subarray(at, at + chunk) : null);
    },
  };
  const box = setup(HOUR_OF_FOOTAGE, {
    answer: () => Promise.resolve(stream),
    limits: { inHandBytes: 500_000 },
  });

  void box.player.seek(T0 + 1 * SECOND);
  await box.settle();
  // AHEAD_SECONDS of pieces of 100 kB (ten), plus at most 500 kB in hand, plus a piece.
  expect(reads * chunk).toBeLessThan(1_000_000 + 500_000 + 2 * 100_000);
  expect(reads * chunk).toBeLessThan(whole.length * 0.6);
  await box.playFor(30);
  expect(reads * chunk).toBeGreaterThan(whole.length * 0.9);
});

test('the first picture comes with the first piece, before the rest of the file has arrived', async () => {
  const pieces = new Uint8Array(file(60));
  let sent = false;
  let rest: (chunk: Uint8Array | null) => void = () => undefined;
  const stream: ByteStream = {
    read: () => {
      if (!sent) {
        sent = true;
        // The init segment and the first two fragments, cut in the middle of the third.
        return Promise.resolve(pieces.subarray(0, 700));
      }
      return new Promise((resolve) => {
        rest = resolve;
      });
    },
  };
  const box = setup(HOUR_OF_FOOTAGE, { answer: () => Promise.resolve(stream) });

  void box.player.seek(T0 + 1 * SECOND);
  await box.settle();
  expect(box.states).toEqual(['loading', 'playing']);
  expect(box.wall()).toBe(1 * SECOND);
  rest(null);
});

test('an earlier seek whose listing answers late does nothing, nor one whose next footage does', async () => {
  let answerListing: (items: RecordedSegment[]) => void = () => undefined;
  let calls = 0;
  const box = setup(HOUR_OF_FOOTAGE, {
    listing: (fromMs, toMs) => {
      calls += 1;
      if (calls === 1) {
        return new Promise((resolve) => {
          answerListing = resolve;
        });
      }
      return Promise.resolve(
        HOUR_OF_FOOTAGE.filter(
          (item) => Date.parse(item.start) < toMs && Date.parse(item.start) + 60_000 > fromMs,
        ),
      );
    },
  });

  void box.player.seek(T0 + 30 * SECOND);
  void box.player.seek(T0 + 600 * SECOND);
  await box.settle();
  answerListing(HOUR_OF_FOOTAGE.slice(0, 2));
  await box.settle();

  expect(box.made).toHaveLength(1);
  expect(box.fetched.map((item) => (item.start - T0) / SECOND)).toEqual([600]);
  expect(box.wall()).toBe(600 * SECOND);
});

test('an earlier seek whose next footage answers late does nothing', async () => {
  let answerNext: (at: number | null) => void = () => undefined;
  const nextFootage = vi.fn(
    () =>
      new Promise<number | null>((resolve) => {
        answerNext = resolve;
      }),
  );
  const box = setup([segment(0), segment(7200)], { nextFootage });

  void box.player.seek(T0 + 3000 * SECOND);
  await box.settle();
  expect(nextFootage).toHaveBeenCalledTimes(1);
  void box.player.seek(T0 + 10 * SECOND);
  await box.settle();
  const listed = box.listed.length;
  answerNext(T0 + 7200 * SECOND);
  await box.settle();

  expect(box.listed).toHaveLength(listed);
  expect(box.fetched.map((item) => (item.start - T0) / SECOND)).toEqual([0]);
  expect(box.wall()).toBe(10 * SECOND);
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

test('the segment being written is followed by its listing: the rest by range when it grew, then the next segment once it closed', async () => {
  vi.setSystemTime(T0 + 75 * SECOND);
  const head = file(12);
  const tail = file(20, 2, 12, false);
  const open = { ...segment(60, 12, true), sizeBytes: head.byteLength };
  const footage = [segment(0), open];
  const box = setup(footage, {
    answer: (start, init) => {
      if (start === T0) return file(60);
      if (start === T0 + 80 * SECOND) return file(40);
      return (init.from ?? 0) === 0 ? head : tail;
    },
  });

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(20);
  // Caught up: the listing is asked again, the file is not (no request that would be a 416).
  const listings = box.listed.length;
  await box.playFor(3);
  expect(box.listed.length).toBeGreaterThan(listings);
  expect(box.fetched.filter((item) => item.start === T0 + 60 * SECOND)).toHaveLength(1);
  expect(box.ranges().at(-1)?.[1]).toBe(72);
  // At the end of what is there, it waits paused rather than stall at every fragment.
  expect(box.video.paused).toBe(true);

  // The segment grew: only what is new is asked for, by range.
  Object.assign(open, { durationMs: 20 * SECOND, sizeBytes: head.byteLength + tail.byteLength });
  await box.playFor(3);
  expect(
    box.fetched.filter((item) => item.start === T0 + 60 * SECOND).map((item) => item.from),
  ).toEqual([undefined, head.byteLength]);
  // Caught up, it waited paused; with a cushion buffered again it plays on.
  expect(box.states).toContain('caughtUp');
  expect(box.ranges().at(-1)?.[1]).toBe(80);
  expect(box.video.paused).toBe(false);

  // It closed and the next one began: the next one plays, across the join.
  Object.assign(open, { open: false });
  // For a moment the next segment has no whole fragment yet, so the listing does not name it.
  await box.playFor(2);
  expect(box.states).not.toContain('ended');
  footage.push(segment(80, 40));
  await box.playFor(20);
  expect(box.fetched.map((item) => (item.start - T0) / SECOND)).toEqual([0, 60, 60, 80]);
  expect(box.wall()).toBeGreaterThan(85 * SECOND);
  expect(box.states).not.toContain('ended');
  expect(box.ranges()).toHaveLength(1);
});

test('a segment being written that stops growing ends playback after its polls, with one request for the file', async () => {
  vi.setSystemTime(T0 + 15 * SECOND);
  const head = file(12);
  const box = setup([{ ...segment(0, 12, true), sizeBytes: head.byteLength }], {
    answer: () => head,
  });

  void box.player.seek(T0 + 2 * SECOND);
  await box.settle();
  await box.playFor(12 + (FOLLOW_POLL_MS / SECOND) * FOLLOW_POLLS + 2);

  expect(box.states).toContain('caughtUp');
  expect(box.states.at(-1)).toBe('ended');
  expect(box.fetched).toHaveLength(1);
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
  /** Everything a stream gives, and in how many chunks. */
  async function drain(stream: ByteStream) {
    const bytes: number[] = [];
    let chunks = 0;
    for (let chunk = await stream.read(); chunk !== null; chunk = await stream.read()) {
      bytes.push(...chunk);
      chunks += 1;
    }
    return { bytes, chunks };
  }
  /** A response whose body comes in these chunks. */
  const inChunks = (status: number, ...chunks: number[][]) =>
    new Response(
      new ReadableStream<Uint8Array>({
        start(controller) {
          for (const chunk of chunks) controller.enqueue(new Uint8Array(chunk));
          controller.close();
        },
      }),
      { status },
    );

  fetchMock.mockResolvedValueOnce(inChunks(200, [1, 2], [3, 4, 5]));
  expect(await drain(await fetchWhole('a.mp4', { signal }))).toEqual({
    bytes: [1, 2, 3, 4, 5],
    chunks: 2,
  });
  expect(fetchMock.mock.calls[0]?.[1]?.headers).toEqual({ Accept: 'video/mp4' });

  fetchMock.mockResolvedValueOnce(new Response(new Uint8Array([4, 5]), { status: 206 }));
  expect((await drain(await fetchWhole('a.mp4', { signal, from: 3 }))).bytes).toEqual([4, 5]);
  expect(fetchMock.mock.calls[1]?.[1]?.headers).toEqual({
    Accept: 'video/mp4',
    Range: 'bytes=3-',
  });

  // A server that ignores the range: what was had is skipped, across chunks.
  fetchMock.mockResolvedValueOnce(inChunks(200, [1, 2], [3, 4], [5]));
  expect((await drain(await fetchWhole('a.mp4', { signal, from: 3 }))).bytes).toEqual([4, 5]);
  fetchMock.mockResolvedValueOnce(new Response(whole, { status: 200 }));
  expect((await drain(await fetchWhole('a.mp4', { signal, from: 3 }))).bytes).toEqual([4, 5]);

  fetchMock.mockResolvedValueOnce(new Response(null, { status: 416 }));
  expect((await drain(await fetchWhole('a.mp4', { signal, from: 5 }))).bytes).toEqual([]);

  fetchMock.mockResolvedValueOnce(new Response(null, { status: 404 }));
  await expect(fetchWhole('a.mp4', { signal })).rejects.toMatchObject({ status: 404 });
});

test('the recorded player passes extra headers to its fetch', async () => {
  const fetchMock = vi
    .spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(new Response(new Uint8Array([1]), { status: 200 }))
    .mockResolvedValueOnce(new Response(new Uint8Array([2]), { status: 206 }));
  const signal = new AbortController().signal;
  const headers = { 'X-Bullseye-Share': 'a-made-up-token' };

  await fetchWhole('a.mp4', { signal, headers });
  await fetchWhole('a.mp4', { signal, headers, from: 3 });

  expect(fetchMock.mock.calls[0]?.[1]?.headers).toEqual({
    Accept: 'video/mp4',
    'X-Bullseye-Share': 'a-made-up-token',
  });
  expect(fetchMock.mock.calls[1]?.[1]?.headers).toEqual({
    Accept: 'video/mp4',
    'X-Bullseye-Share': 'a-made-up-token',
    Range: 'bytes=3-',
  });
});

const FRAME_SECONDS = 0.04;

test('the read-ahead grows in proportion to the rate and keeps the 1x amount below it', () => {
  expect(aheadSecondsAt(0.25)).toBe(AHEAD_SECONDS);
  expect(aheadSecondsAt(1)).toBe(AHEAD_SECONDS);
  expect(aheadSecondsAt(2)).toBe(2 * AHEAD_SECONDS);
  expect(aheadSecondsAt(8)).toBe(8 * AHEAD_SECONDS);
  expect(aheadSecondsAt(16)).toBe(16 * AHEAD_SECONDS);
});

test('at 16x the player reads far enough ahead not to stall on every segment; at 1x it still reads only AHEAD_SECONDS', async () => {
  const slow = setup(HOUR_OF_FOOTAGE);
  void slow.player.seek(T0 + 70 * SECOND);
  await slow.settle();
  const slowEnd = slow.ranges().at(-1)?.[1] ?? 0;
  expect(slowEnd - slow.video.currentTime).toBeLessThanOrEqual(AHEAD_SECONDS + 2);

  const fast = setup(HOUR_OF_FOOTAGE);
  fast.player.setRate(16);
  void fast.player.seek(T0 + 70 * SECOND);
  await fast.settle();
  await fast.playFor(1);
  expect(fast.video.playbackRate).toBe(16);
  const fastEnd = fast.ranges().at(-1)?.[1] ?? 0;
  // Several files in hand, well past the 1x amount, and in time for 16 s of picture a second.
  expect(fastEnd - fast.video.currentTime).toBeGreaterThan(8 * AHEAD_SECONDS);
  expect(fast.fetched.length).toBeGreaterThan(slow.fetched.length);
  expect(fast.states.at(-1)).toBe('playing');
});

test('one frame back lands on that frame, not on the keyframe before it: in the buffer', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 71_040);
  await box.settle();
  box.player.pause();

  // 26 frames after the keyframe at 70 s; the picture to land on is 25 frames after it.
  await box.player.seek((box.player.pictureTimeMs ?? 0) - FRAME_SECONDS * SECOND);

  expect(box.video.currentTime).toBeCloseTo(11.0, 6);
  expect(Math.abs(box.video.currentTime - 11.0)).toBeLessThan(FRAME_SECONDS / 2);
  expect(box.video.paused).toBe(true);
  expect(box.states.at(-1)).toBe('paused');
  expect(box.fetched).toHaveLength(1);
});

test('one frame back from just after a keyframe lands on the last frame of the group before it, decoded from its keyframe', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  // 20 ms after the keyframe at 70 s: nothing before it is buffered.
  void box.player.seek(T0 + 70_020);
  await box.settle();
  box.player.pause();
  expect(box.ranges()[0]?.[0]).toBe(10);

  const target = (box.player.pictureTimeMs ?? 0) - FRAME_SECONDS * SECOND;
  void box.player.seek(target);
  await box.settle();

  // The group before starts at 68 s; the playhead is on the exact frame, not at 68 s.
  expect(box.video.currentTime).toBeCloseTo(9.98, 6);
  expect(Math.abs((box.player.pictureTimeMs ?? 0) - target)).toBeLessThan(
    (FRAME_SECONDS * SECOND) / 2,
  );
  expect(box.video.paused).toBe(true);
  expect(box.states.at(-1)).toBe('paused');
  expect(box.ranges()[0]?.[0]).toBe(8);
});

test('one frame forward is a precise seek too, in the buffer and across the start of the next group', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 71_960);
  await box.settle();
  box.player.pause();

  await box.player.seek(T0 + 71_960 + 40);
  expect(box.video.currentTime).toBeCloseTo(12.0, 6);
  await box.player.seek(T0 + 72_040);
  expect(box.video.currentTime).toBeCloseTo(12.04, 6);
  expect(box.video.paused).toBe(true);
});

test('the time of the picture is exact once it is up and unknown before', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  expect(box.player.pictureTimeMs).toBeNull();
  const started = box.player.seek(T0 + 71_040);
  expect(box.player.pictureTimeMs).toBeNull();
  await box.settle();
  await started;
  expect(box.player.pictureTimeMs).toBe(T0 + 71_040);
  box.video.playTo(12.25);
  expect(box.player.pictureTimeMs).toBe(T0 + 72_250);
});

test('the keyframe a preview snaps to is the last one at or before the moment, else the moment', () => {
  expect(snapToKeyframe([0, 2, 4, 6], 5.9)).toBe(4);
  expect(snapToKeyframe([0, 2, 4, 6], 6)).toBe(6);
  expect(snapToKeyframe([6, 0, 4, 2], 3.99)).toBe(2);
  expect(snapToKeyframe([4, 6], 3)).toBe(3);
  expect(snapToKeyframe([], 3)).toBe(3);
});

/** The preview seek of a moment in the buffer: the video seeks, and says `seeked`. */
async function previewInBuffer(box: ReturnType<typeof setup>, timeMs: number) {
  const landed = box.player.previewSeek(timeMs);
  await vi.advanceTimersByTimeAsync(0);
  box.video.emit('seeked');
  await landed;
}

test('a preview in the buffer lands on a keyframe, paused, without fetching', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 70_020);
  await box.settle();
  const fetched = box.fetched.length;
  expect(box.video.paused).toBe(false);

  // 15.5 s into the file; keyframes are 2 s apart: it lands on 14 s.
  await previewInBuffer(box, T0 + 75_500);

  expect(box.video.currentTime).toBe(14);
  expect(box.video.paused).toBe(true);
  expect(box.fetched).toHaveLength(fetched);
  expect(box.made).toHaveLength(1);
  // The time of the picture is the keyframe's.
  expect(box.times.at(-1)).toBe(T0 + 74_000);
});

test('a preview uses fastSeek where the video has it', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 70_020);
  await box.settle();
  const fastSeek = vi.fn();
  box.video.fastSeek = fastSeek;
  const seeks = box.video.seeks.length;

  await previewInBuffer(box, T0 + 75_500);

  expect(fastSeek).toHaveBeenCalledWith(14);
  expect(box.video.seeks).toHaveLength(seeks);
});

test('a preview that is not heard back as seeked settles after a short wait', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 70_020);
  await box.settle();

  let done = false;
  void box.player.previewSeek(T0 + 75_500).then(() => {
    done = true;
  });
  await vi.advanceTimersByTimeAsync(PREVIEW_SEEKED_TIMEOUT_MS - 50);
  expect(done).toBe(false);
  await vi.advanceTimersByTimeAsync(100);
  expect(done).toBe(true);
});

test('the wait for a preview seek is shorter than a seek counted as slow', () => {
  expect(PREVIEW_SEEKED_TIMEOUT_MS).toBeLessThan(PREVIEW_SLOW_MS);
});

/** A file whose first 700 bytes are there, and the rest is let in by the test, a chunk at a time. */
function trickle() {
  const bytes = new Uint8Array(file(60));
  const counts = { reads: 0 };
  let release: (chunk: Uint8Array | null) => void = () => undefined;
  const make = (): ByteStream => {
    let at = 0;
    return {
      read: () => {
        counts.reads += 1;
        if (at === 0) {
          at = 700;
          return Promise.resolve(bytes.subarray(0, 700));
        }
        return new Promise((resolve) => {
          release = resolve;
        });
      },
    };
  };
  return {
    counts,
    make,
    more: () => {
      release(bytes.subarray(700, 1400));
    },
  };
}

test('a preview reads no further than the first pictures, and the exact seek after it fetches the file again', async () => {
  const { counts, make, more } = trickle();
  const box = setup(HOUR_OF_FOOTAGE, { answer: () => Promise.resolve(make()) });

  void box.player.previewSeek(T0 + 5_000);
  await box.settle();
  expect(box.states).toContain('playing');
  expect(box.video.paused).toBe(true);
  expect(counts.reads).toBe(2);

  // The next chunk arrives: it is not taken, and the file is not asked for again.
  more();
  await box.settle();
  expect(counts.reads).toBe(2);
  expect(box.fetched).toHaveLength(1);

  // The run holds the first pictures only: the exact seek does not trust its buffer.
  void box.player.seek(T0 + 5_000);
  await box.settle();
  expect(box.fetched).toHaveLength(2);
  expect(box.video.paused).toBe(false);
});

test('a preview within one group of pictures of the last one fetches and moves nothing', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 70_020);
  await box.settle();
  await previewInBuffer(box, T0 + 75_500);
  const seeks = box.video.seeks.length;
  const fetched = box.fetched.length;

  // Half a second later is the same group (2 s): it settles at once.
  await box.player.previewSeek(T0 + 76_000);
  expect(box.video.seeks).toHaveLength(seeks);
  expect(box.fetched).toHaveLength(fetched);
});

test('a preview outside the buffer fetches the file, holds the last frame until the new one is up, and stays paused', async () => {
  const hold = vi.fn();
  const box = setup(HOUR_OF_FOOTAGE, { holdPicture: hold });
  void box.player.seek(T0 + 70_020);
  await box.settle();
  const plays = box.video.plays;

  const landed = box.player.previewSeek(T0 + 20 * 60 * SECOND);
  // Told before the source goes.
  expect(hold.mock.calls).toEqual([[true]]);
  await box.settle();
  await landed;
  // The new source is in and placed, but has shown nothing: the old frame is still held.
  expect(hold.mock.calls).toEqual([[true]]);
  box.video.present(1200);

  expect(hold.mock.calls).toEqual([[true], [false]]);
  expect(box.fetched.at(-1)?.start).toBe(T0 + 20 * 60 * SECOND);
  expect(box.video.paused).toBe(true);
  expect(box.video.plays).toBe(plays);
  expect(box.states.at(-1)).toBe('playing');
});

test('the exact seek after a preview plays from the released moment, in the same run when it is buffered', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 70_020);
  await box.settle();
  await previewInBuffer(box, T0 + 75_500);
  expect(box.video.paused).toBe(true);

  await box.player.seek(T0 + 76_300);

  expect(box.video.currentTime).toBeCloseTo(16.3, 6);
  expect(box.video.paused).toBe(false);
  expect(box.made).toHaveLength(1);
});

test('a preview is not the viewer’s pause: a viewer who had paused stays paused after the exact seek', async () => {
  const box = setup(HOUR_OF_FOOTAGE);
  void box.player.seek(T0 + 70_020);
  await box.settle();
  box.player.pause();

  await previewInBuffer(box, T0 + 75_500);
  await box.player.seek(T0 + 76_300);

  expect(box.video.paused).toBe(true);
  expect(box.player.paused).toBe(true);
});

test('a player that replaces one whose frame is held lets the frame go with its own first picture', async () => {
  const hold = vi.fn();
  const box = setup(HOUR_OF_FOOTAGE, { holdPicture: hold, holdingPicture: true });

  void box.player.previewSeek(T0 + 20 * 60 * SECOND);
  expect(hold).not.toHaveBeenCalled();
  await box.settle();

  // The first picture of its own, not the source being placed, lets the frame go.
  expect(hold).not.toHaveBeenCalled();
  box.video.present(1200);

  expect(hold.mock.calls).toEqual([[false]]);
  expect(box.video.paused).toBe(true);
});

test('a new stream that shows no frame keeps the old one held and says it is loading, until a frame shows', async () => {
  const hold = vi.fn();
  const box = setup(HOUR_OF_FOOTAGE, { holdPicture: hold, holdingPicture: true });

  void box.player.seek(T0 + 20 * 60 * SECOND);
  await box.settle();
  expect(box.states.at(-1)).toBe('playing');

  await vi.advanceTimersByTimeAsync(FIRST_FRAME_SLOW_MS + 10);
  // Slow: the frame is not let go to the background; the picture says it is catching up.
  expect(box.states.at(-1)).toBe('loading');
  await vi.advanceTimersByTimeAsync(FIRST_FRAME_SLOW_MS * 10);
  expect(hold).not.toHaveBeenCalled();

  box.video.present(1200);
  expect(hold.mock.calls).toEqual([[false]]);
  expect(box.states.at(-1)).toBe('playing');
});

test('a seek to a time that is not buffered holds the frame on screen until the new source shows one', async () => {
  const hold = vi.fn();
  const box = setup(HOUR_OF_FOOTAGE, { holdPicture: hold });
  void box.player.seek(T0 + 70_020);
  await box.settle();
  // The first start held nothing: there was no picture to hold.
  expect(hold).not.toHaveBeenCalled();

  void box.player.seek(T0 + 20 * 60 * SECOND);
  // Told before the source goes.
  expect(hold.mock.calls).toEqual([[true]]);
  await box.settle();
  expect(hold.mock.calls).toEqual([[true]]);
  box.video.present(1200);

  expect(hold.mock.calls).toEqual([[true], [false]]);
  expect(box.video.paused).toBe(false);
});

test('a seek that replaces one still waiting for its frame leaves one wait, not two', async () => {
  const hold = vi.fn();
  const box = setup(HOUR_OF_FOOTAGE, { holdPicture: hold, holdingPicture: true });
  void box.player.seek(T0 + 20 * 60 * SECOND);
  await box.settle();
  expect(box.video.frameCallbacksWaiting).toBe(1);

  void box.player.seek(T0 + 40 * 60 * SECOND);
  await box.settle();

  expect(box.video.frameCallbacksWaiting).toBe(1);
  expect(hold).not.toHaveBeenCalled();
  box.video.present(2400);
  expect(hold.mock.calls).toEqual([[false]]);
});

test('stopping while the old frame waits for the new one lets it go once, and nothing later calls back', async () => {
  const hold = vi.fn();
  const box = setup(HOUR_OF_FOOTAGE, { holdPicture: hold, holdingPicture: true });
  void box.player.seek(T0 + 20 * 60 * SECOND);
  await box.settle();

  box.player.stop();
  box.video.present(1200);
  await vi.advanceTimersByTimeAsync(FIRST_FRAME_SLOW_MS * 2);

  expect(hold.mock.calls).toEqual([[false]]);
  expect(box.video.frameCallbacksWaiting).toBe(0);
});

test('stopping during a preview that holds the frame lets the frame go', async () => {
  const hold = vi.fn();
  const box = setup(HOUR_OF_FOOTAGE, { holdPicture: hold });
  void box.player.seek(T0 + 70_020);
  await box.settle();

  void box.player.previewSeek(T0 + 20 * 60 * SECOND);
  box.player.stop();

  expect(hold.mock.calls).toEqual([[true], [false]]);
});
