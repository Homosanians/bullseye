import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import type { RecordedSegment, SegmentAudio } from '../api/types';
import { FakeVideo, fakeSourceClass, pieceSpan, recordedFile } from './fakes';
import { fragmentTrack } from './fragment';
import {
  RecordedPlayer,
  RecordingFetchError,
  TICK_MS,
  fetchWhole,
  type ByteStream,
  type FetchBytesInit,
  type RecordedPlayerOptions,
} from './recordedPlayer';

const T0 = Date.parse('2026-10-13T08:00:00.000Z');
const SECOND = 1000;
const AAC: SegmentAudio = { codec: 'AAC', sampleRate: 16000, channels: 1, expired: false };

const segment = (
  offsetSeconds: number,
  seconds = 60,
  open = false,
  audio: SegmentAudio | null = null,
): RecordedSegment => ({
  start: new Date(T0 + offsetSeconds * SECOND).toISOString(),
  durationMs: seconds * SECOND,
  sizeBytes: 1000,
  open,
  audio,
});

/** A recorded file of `seconds`, a keyframe every `gop` s; from `from` on without its init, for a tail. */
function file(seconds: number, gop = 2, from = 0, withInit = true): ArrayBuffer {
  const starts: number[] = [];
  for (let at = from; at < seconds - 1e-9; at += gop) starts.push(at);
  return recordedFile(starts, { withInit, endSeconds: seconds });
}

function box(type: string, ...parts: number[][]): number[] {
  const body = parts.flat();
  return [...u32(body.length + 8), ...Array.from(type, (letter) => letter.charCodeAt(0)), ...body];
}

function u32(value: number): number[] {
  return [(value >>> 24) & 255, (value >>> 16) & 255, (value >>> 8) & 255, value & 255];
}

const RATE = 16_000;

/** One audio fragment of track 2, timed at the sample rate, as the recorder writes one. */
function audioFragment(seconds: number, length: number): number[] {
  const trun = [
    ...u32(0x701),
    ...u32(1),
    ...u32(100),
    ...u32(Math.round(length * RATE)),
    ...u32(5),
    ...u32(0x02000000),
  ];
  return [
    ...box(
      'moof',
      box('mfhd', u32(0), u32(1)),
      box(
        'traf',
        box('tfhd', u32(0x020000), u32(2)),
        box('tfdt', u32(0x01000000), u32(0), u32(Math.round(seconds * RATE))),
        box('trun', trun),
      ),
    ),
    ...box('mdat', [0, 0, 0, 1, 0x21]),
  ];
}

/**
 * The both-tracks view of a recorded file (D19): an init with the video's track (1) and the
 * audio's (2), then for every group of pictures its video fragment and an audio fragment of the
 * same stretch.
 */
function bothTracks(seconds: number, gop = 2, from = 0, withInit = true): ArrayBuffer {
  const init = [
    ...box('ftyp', [105, 115, 111, 54]),
    ...box(
      'moov',
      box(
        'trak',
        box('tkhd', u32(0), u32(0), u32(0), u32(1)),
        box(
          'mdia',
          box('mdhd', u32(0), u32(0), u32(0), u32(90_000), u32(0), u32(0)),
          box(
            'minf',
            box(
              'stbl',
              box(
                'stsd',
                u32(0),
                u32(1),
                box('avc1', new Array<number>(78).fill(0), box('avcC', [1, 0x64, 0, 0x1f, 0xff])),
              ),
            ),
          ),
        ),
      ),
      box(
        'trak',
        box('tkhd', u32(0), u32(0), u32(0), u32(2)),
        box('mdia', box('mdhd', u32(0), u32(0), u32(0), u32(RATE), u32(0), u32(0))),
      ),
    ),
  ];
  const fragments: number[] = [];
  for (let at = from; at < seconds - 1e-9; at += gop) {
    const until = Math.min(at + gop, seconds);
    const video = recordedFile([at], { withInit: false, endSeconds: until });
    fragments.push(...new Uint8Array(video), ...audioFragment(at, until - at));
  }
  return new Uint8Array([...(withInit ? init : []), ...fragments]).buffer;
}

/** The stretch a piece covers, the audio's in its own timescale. */
const spanOf = (bytes: ArrayBuffer) =>
  pieceSpan(bytes, fragmentTrack(bytes) === 2 ? RATE : undefined);

let attach: MockInstance<typeof URL.createObjectURL>;

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(T0 + 3_600_000);
  attach = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:recording');
  vi.spyOn(URL, 'revokeObjectURL').mockReturnValue(undefined);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

type Answer = ArrayBuffer | ByteStream | RecordingFetchError;

/** A player whose `url` names a segment by its start and the view asked for, as `recordingUrl` does. */
function setup(
  footage: RecordedSegment[],
  answer: (start: number, url: string, init: FetchBytesInit) => Answer,
  overrides: Partial<RecordedPlayerOptions> = {},
  supported?: (type: string) => boolean,
  /** What an append makes playable: by default its own stretch. */
  playable: (bytes: ArrayBuffer) => [number, number] | null = spanOf,
) {
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass(supported);
  const fetched: { url: string; from: number | undefined }[] = [];
  /** How many arguments every call of `url` had. */
  const urlArity: number[] = [];
  const player = new RecordedPlayer({
    video,
    mediaSource: Source,
    segments: (fromMs, toMs) =>
      Promise.resolve(
        footage.filter(
          (item) =>
            Date.parse(item.start) < toMs && Date.parse(item.start) + item.durationMs > fromMs,
        ),
      ),
    url: (...args: unknown[]) => {
      urlArity.push(args.length);
      const [item, view] = args as [
        RecordedSegment,
        { tracks: string; audio: string; after?: number } | undefined,
      ];
      const start = String((Date.parse(item.start) - T0) / SECOND);
      if (view === undefined) return start;
      const after = view.after === undefined ? '' : `&after=${String(view.after)}`;
      return `${start}?tracks=${view.tracks}&audio=${view.audio}${after}`;
    },
    fetchBytes: (url, init) => {
      fetched.push({ url, from: init.from });
      const result = answer(T0 + Number(url.split('?')[0]) * SECOND, url, init);
      if (result instanceof Error) return Promise.reject(result);
      return Promise.resolve(result);
    },
    onState: () => undefined,
    onTime: () => undefined,
    ...overrides,
  });

  async function settle() {
    for (let round = 0; round < 1000; round++) {
      await vi.advanceTimersByTimeAsync(0);
      let moved = false;
      for (const each of made) {
        const attached = attach.mock.calls.some(([object]) => object === (each as unknown));
        if (each.readyState === 'closed' && attached) {
          each.open();
          moved = true;
        }
        if (each.buffer.complete(playable)) moved = true;
      }
      if (!moved) {
        await vi.advanceTimersByTimeAsync(0);
        if (!made.some((each) => each.buffer.updating)) return;
      }
    }
  }

  async function playFor(seconds: number) {
    for (let done = 0; done < seconds; done += TICK_MS / SECOND) {
      if (!video.paused) video.playTo(video.currentTime + TICK_MS / SECOND);
      await vi.advanceTimersByTimeAsync(TICK_MS);
      await settle();
    }
  }

  return { player, video, made, fetched, urlArity, settle, playFor };
}

/** Footage whose second segment is being written, and grows once; then a seek far back. */
async function followAndSeek(overrides: Partial<RecordedPlayerOptions> = {}) {
  vi.setSystemTime(T0 + 75 * SECOND);
  const head = file(12);
  const tail = file(20, 2, 12, false);
  const open = { ...segment(60, 12, true, AAC), sizeBytes: head.byteLength };
  const footage = [segment(0, 60, false, AAC), open];
  const box = setup(
    footage,
    (start, _url, init) => {
      if (start === T0) return file(60);
      return (init.from ?? 0) === 0 ? head : tail;
    },
    overrides,
  );
  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(23);
  Object.assign(open, { durationMs: 20 * SECOND, sizeBytes: head.byteLength + tail.byteLength });
  await box.playFor(3);
  void box.player.seek(T0 + 10 * SECOND);
  await box.settle();
  return box;
}

test('a muted recorded player makes exactly today’s requests', async () => {
  const box = await followAndSeek();
  // Recorded from main before the players took audio.
  expect(box.fetched).toEqual([
    { url: '0', from: undefined },
    { url: '60', from: undefined },
    { url: '60', from: 877 },
    { url: '0', from: undefined },
  ]);
  expect(new Set(box.urlArity)).toEqual(new Set([1]));
});

const TRANSCODED = { audio: 'aac@16000/1', mime: 'audio/mp4; codecs="mp4a.40.2"' };
const BOTH = 'video/mp4; codecs="avc1.64001F, mp4a.40.2"';

test('an unmuted recorded player asks every segment of the run for the same audio format', async () => {
  // Sound in the first segment, none in the second, expired in the third: one format for all.
  const footage = [
    segment(0, 60, false, AAC),
    segment(60, 60, false, null),
    segment(120, 60, false, { ...AAC, expired: true }),
  ];
  const box = setup(footage, () => bothTracks(60), { audio: TRANSCODED });

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  expect(box.video.currentTime).toBe(50);
  await box.playFor(80);

  expect(box.fetched).toEqual([
    { url: '0?tracks=all&audio=aac@16000/1', from: undefined },
    { url: '60?tracks=all&audio=aac@16000/1', from: undefined },
    { url: '120?tracks=all&audio=aac@16000/1', from: undefined },
  ]);
  // One SourceBuffer for both tracks, made once for the run.
  expect(box.made).toHaveLength(1);
  expect(box.made[0]?.mimes).toEqual([BOTH]);
  // Audio fragments are not keyframes of the picture: the playhead went where it was asked.
  expect(box.video.seeks).toEqual([50]);
});

test('a non pass view is followed by after and never by a byte range', async () => {
  vi.setSystemTime(T0 + 75 * SECOND);
  const head = bothTracks(12);
  const tail = bothTracks(20, 2, 12, false);
  const open = { ...segment(60, 12, true, AAC), sizeBytes: 100 };
  const footage = [segment(0, 60, false, AAC), open];
  const box = setup(
    footage,
    (start, url) => {
      if (start === T0) return bothTracks(60);
      if (!url.includes('after=')) {
        // The server counts what it served: six groups of pictures, each a video and an audio fragment.
        const whole = new Uint8Array(head);
        let given = false;
        return {
          fragments: 12,
          read: () => {
            const chunk = given ? null : whole;
            given = true;
            return Promise.resolve(chunk);
          },
        };
      }
      return tail;
    },
    { audio: TRANSCODED },
  );

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(23);
  expect(box.fetched.filter((item) => item.url.startsWith('60'))).toHaveLength(1);

  // The listing says the file grew (the view's bytes are not the file's): the fragments after
  // those had, without a range.
  Object.assign(open, { durationMs: 20 * SECOND, sizeBytes: 200 });
  await box.playFor(3);

  expect(box.fetched).toEqual([
    { url: '0?tracks=all&audio=aac@16000/1', from: undefined },
    { url: '60?tracks=all&audio=aac@16000/1', from: undefined },
    { url: '60?tracks=all&audio=aac@16000/1&after=12', from: undefined },
  ]);
  expect(box.made[0]?.buffer.ranges.at(-1)?.[1]).toBe(80);
});

test('a sound run always follows a growing file by after, whatever its format is called', async () => {
  // `recordedFormatFor` never gives `pass` any more; were a run to carry it, it still pages by
  // `after`: the both-tracks view has no Range.
  vi.setSystemTime(T0 + 75 * SECOND);
  const head = bothTracks(12);
  const tail = bothTracks(20, 2, 12, false);
  const open = { ...segment(60, 12, true, AAC), sizeBytes: head.byteLength };
  const footage = [segment(0, 60, false, AAC), open];
  const box = setup(
    footage,
    (start, url) => {
      if (start === T0) return bothTracks(60);
      return url.includes('after=') ? tail : head;
    },
    { audio: { audio: 'pass', mime: 'audio/mp4; codecs="mp4a.40.2"' } },
  );

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(23);
  Object.assign(open, { durationMs: 20 * SECOND, sizeBytes: head.byteLength + tail.byteLength });
  await box.playFor(3);

  expect(box.fetched).toEqual([
    { url: '0?tracks=all&audio=pass', from: undefined },
    { url: '60?tracks=all&audio=pass', from: undefined },
    { url: '60?tracks=all&audio=pass&after=12', from: undefined },
  ]);
});

test('the browser fetch passes on how many fragments the server says it served', async () => {
  const fetchMock = vi.fn<typeof fetch>();
  vi.stubGlobal('fetch', fetchMock);
  const signal = new AbortController().signal;
  fetchMock.mockResolvedValueOnce(
    new Response(new Uint8Array([1]), { status: 200, headers: { 'Bullseye-Fragments': '7' } }),
  );
  fetchMock.mockResolvedValueOnce(new Response(new Uint8Array([1]), { status: 200 }));

  expect((await fetchWhole('a.mp4?tracks=all&audio=opus@8000/1', { signal })).fragments).toBe(7);
  expect((await fetchWhole('a.mp4', { signal })).fragments).toBeUndefined();
  vi.unstubAllGlobals();
});

test('a browser that does not take picture and sound in one buffer plays muted, and says the sound is unsupported', async () => {
  const failures: string[] = [];
  const box = setup(
    [segment(0, 60, false, AAC)],
    (_start, url) => (url.includes('?') ? bothTracks(60) : file(60)),
    { audio: TRANSCODED, onAudioFailed: (failure) => failures.push(failure) },
    (type) => !type.includes(','),
  );

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();

  expect(failures).toEqual(['unsupported']);
  expect(box.fetched.map((item) => item.url)).toEqual(['0?tracks=all&audio=aac@16000/1', '0']);
  expect(box.made.map((source) => source.mimes)).toEqual([['video/mp4; codecs="avc1.64001F"']]);
  expect(box.video.currentTime).toBe(50);
});

test('a segment whose sound the box cannot give is asked again for its picture, and the run plays on muted', async () => {
  // A box from before it served silence there answers 415 for an older G.711 segment in an AAC run.
  const failures: string[] = [];
  const box = setup(
    [segment(0, 60, false, AAC)],
    (_start, url) => (url.includes('?') ? new RecordingFetchError(415) : file(60)),
    { audio: TRANSCODED, onAudioFailed: (failure) => failures.push(failure) },
  );

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(3);

  expect(failures).toEqual(['unsupported']);
  expect(box.fetched.map((item) => item.url)).toEqual(['0?tracks=all&audio=aac@16000/1', '0']);
  expect(box.video.currentTime).toBeGreaterThan(50);
});

test('a 415 in a sound run restarts the run muted at the playhead', async () => {
  // The first file came with its sound into a both-tracks buffer; the next one's sound the box
  // cannot give. Chrome takes no picture-only init into that buffer: a fresh one, muted.
  const failures: string[] = [];
  const box = setup(
    [segment(0, 60, false, AAC), segment(60, 60, false, AAC)],
    (start, url) => {
      if (!url.includes('?')) return file(60);
      return start === T0 ? bothTracks(60) : new RecordingFetchError(415);
    },
    { audio: TRANSCODED, onAudioFailed: (failure) => failures.push(failure) },
  );

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(2);

  expect(failures).toEqual(['unsupported']);
  expect(box.fetched.map((item) => item.url)).toEqual([
    '0?tracks=all&audio=aac@16000/1',
    '60?tracks=all&audio=aac@16000/1',
    '0',
    '60',
  ]);
  expect(box.made.map((source) => source.mimes)).toEqual([
    [BOTH],
    ['video/mp4; codecs="avc1.64001F"'],
  ]);
  // From where the picture was, not from the run's start.
  expect(box.video.currentTime).toBeGreaterThanOrEqual(50);
  expect(box.video.paused).toBe(false);
  expect(box.player.soundFiles).toBeNull();
});

/** A sound run whose first file gives its init and no picture yet, and whose next file is a 415. */
function refusedBeforePicture(overrides: Partial<RecordedPlayerOptions> = {}) {
  return setup(
    [segment(0, 60, false, AAC), segment(60, 60, false, AAC)],
    (start, url) => {
      if (!url.includes('?')) return file(60);
      if (start !== T0) return new RecordingFetchError(415);
      // Its init and a stretch of sound, no picture yet.
      return new Uint8Array([...new Uint8Array(bothTracks(0)), ...audioFragment(50, 2)]).buffer;
    },
    { audio: TRANSCODED, ...overrides },
  );
}

test('a 415 before the first picture restarts the run muted at the moment asked for', async () => {
  const failures: string[] = [];
  const box = refusedBeforePicture({ onAudioFailed: (failure) => failures.push(failure) });

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();

  expect(failures).toEqual(['unsupported']);
  expect(box.fetched.map((item) => item.url).slice(0, 3)).toEqual([
    '0?tracks=all&audio=aac@16000/1',
    '60?tracks=all&audio=aac@16000/1',
    '0',
  ]);
  expect(box.made.at(-1)?.mimes).toEqual(['video/mp4; codecs="avc1.64001F"']);
  // Not the segment's start, where the playhead stood before any picture.
  expect(box.video.currentTime).toBe(50);
});

test('a 415 restart of a paused run stays paused', async () => {
  const box = setup(
    [segment(0, 60, false, AAC), segment(60, 60, false, AAC)],
    (start, url) => {
      if (!url.includes('?')) return file(60);
      return start === T0 ? bothTracks(60) : new RecordingFetchError(415);
    },
    { audio: TRANSCODED },
  );

  box.player.pause();
  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(2);

  expect(box.made.map((source) => source.mimes)).toEqual([
    [BOTH],
    ['video/mp4; codecs="avc1.64001F"'],
  ]);
  expect(box.player.paused).toBe(true);
  expect(box.video.paused).toBe(true);
  expect(box.video.currentTime).toBe(50);
});

test('playback counts the files that came silent', async () => {
  const footage = [segment(0, 60, false, AAC), segment(60, 60, false, null)];
  const box = setup(
    footage,
    (start) => {
      const whole = new Uint8Array(bothTracks(60));
      let given = false;
      return {
        // The second file has no sound: the box gives it a silent track and says so.
        ...(start === T0 ? {} : { silent: true }),
        read: () => {
          const chunk = given ? null : whole;
          given = true;
          return Promise.resolve(chunk);
        },
      };
    },
    { audio: TRANSCODED },
  );

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(2);

  expect(box.fetched).toHaveLength(2);
  expect(box.player.soundFiles).toEqual({ silent: 1, fetched: 2 });
});

test('the browser fetch says when the server sent a silent track', async () => {
  const fetchMock = vi.fn<typeof fetch>();
  vi.stubGlobal('fetch', fetchMock);
  const signal = new AbortController().signal;
  fetchMock.mockResolvedValueOnce(
    new Response(new Uint8Array([1]), { status: 200, headers: { 'Bullseye-Audio': 'silent' } }),
  );
  fetchMock.mockResolvedValueOnce(new Response(new Uint8Array([1]), { status: 200 }));

  expect((await fetchWhole('a.mp4?tracks=all&audio=opus@8000/1', { signal })).silent).toBe(true);
  expect(
    (await fetchWhole('a.mp4?tracks=all&audio=opus@8000/1', { signal })).silent,
  ).toBeUndefined();
  vi.unstubAllGlobals();
});

test('seeking in unmuted playback keeps the run’s format', async () => {
  const footage = Array.from({ length: 10 }, (_, index) => segment(index * 60, 60, false, AAC));
  const box = setup(footage, () => bothTracks(60), { audio: TRANSCODED });

  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  void box.player.seek(T0 + 400 * SECOND);
  await box.settle();
  void box.player.seek(T0 + 10 * SECOND);
  await box.settle();

  expect(box.fetched.map((item) => item.url)).toEqual([
    '0?tracks=all&audio=aac@16000/1',
    // Read ahead: the next file of the first run.
    '60?tracks=all&audio=aac@16000/1',
    '360?tracks=all&audio=aac@16000/1',
    '0?tracks=all&audio=aac@16000/1',
  ]);
  expect(box.made.map((source) => source.mimes)).toEqual([[BOTH], [BOTH], [BOTH]]);
  expect(box.video.currentTime).toBe(10);
});

test('a sound run whose picture cannot play for want of sound at the playhead plays on muted and says so', async () => {
  // One SourceBuffer holds both tracks, and the browser plays only where both are buffered: a
  // recording whose sound does not cover the picture's moment buffers nothing playable, and the
  // picture stands still under a "playing" player. It restarts muted where it stood.
  const failures: string[] = [];
  const box = setup(
    [segment(0, 60, false, AAC), segment(60, 60, false, AAC)],
    (_start, url) => (url.includes('?') ? bothTracks(60) : file(60)),
    { audio: TRANSCODED, onAudioFailed: (failure) => failures.push(failure) },
  );
  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  const sounded = box.made[0];
  if (!sounded) throw new Error('no media source');
  // Nothing is playable: the ranges of the both-tracks buffer stay empty, and the playhead stands.
  for (let waited = 0; waited < 5 * SECOND; waited += TICK_MS) {
    sounded.buffer.ranges = [];
    await vi.advanceTimersByTimeAsync(TICK_MS);
    await box.settle();
    sounded.buffer.ranges = [];
  }

  expect(failures).toEqual(['unsupported']);
  expect(box.made.at(-1)?.mimes).toEqual(['video/mp4; codecs="avc1.64001F"']);
  expect(box.fetched.at(-1)?.url).not.toContain('tracks=');
  expect(box.video.currentTime).toBe(50);
  await box.playFor(2);
  expect(box.video.currentTime).toBeGreaterThan(50);
});

/**
 * The both-tracks buffer as a browser has it: playable only where both tracks are. The audio of
 * these files follows the picture of the same stretch, so an audio fragment makes its stretch
 * playable and a picture alone makes nothing.
 */
const bothBuffered = (bytes: ArrayBuffer) => (fragmentTrack(bytes) === 2 ? spanOf(bytes) : null);

/** Plays on as a browser does: only as far as the buffer can play. */
async function playBuffered(box: ReturnType<typeof setup>, seconds: number) {
  const source = box.made.at(-1);
  for (let done = 0; done < seconds; done += TICK_MS / SECOND) {
    const edge = box.made.at(-1)?.buffer.ranges.at(-1)?.[1] ?? 0;
    if (source === box.made.at(-1) && !box.video.paused && box.video.currentTime < edge) {
      box.video.playTo(Math.min(edge, box.video.currentTime + TICK_MS / SECOND));
    }
    await vi.advanceTimersByTimeAsync(TICK_MS);
    await box.settle();
  }
}

test('sound that comes seconds after its picture is waited for, and the run keeps its sound', async () => {
  // A slow link, or the newest stretch of a file still being written: the sound lags the picture
  // by a fragment and comes 4 s late. That is not a recording without sound.
  const failures: string[] = [];
  const video = (at: number) =>
    new Uint8Array(recordedFile([at], { withInit: false, endSeconds: at + 2 }));
  const audio = (at: number) => new Uint8Array(audioFragment(at, 2));
  const first = new Uint8Array([...new Uint8Array(bothTracks(0)), ...video(0), ...video(2)]);
  const rest: number[] = [...audio(0), ...audio(2)];
  for (let at = 4; at < 60; at += 2) rest.push(...video(at), ...audio(at));
  const box = setup(
    [segment(0, 60, false, AAC)],
    (_start, url) => {
      if (!url.includes('?')) return file(60);
      const chunks: (() => Promise<Uint8Array | null>)[] = [
        () => Promise.resolve(first),
        () =>
          new Promise((resolve) => {
            setTimeout(() => {
              resolve(new Uint8Array(rest));
            }, 4 * SECOND);
          }),
      ];
      return { read: () => chunks.shift()?.() ?? Promise.resolve(null) };
    },
    { audio: TRANSCODED, onAudioFailed: (failure) => failures.push(failure) },
    undefined,
    bothBuffered,
  );
  void box.player.seek(T0);
  await box.settle();
  await playBuffered(box, 10);

  expect(failures).toEqual([]);
  expect(box.made).toHaveLength(1);
  expect(box.fetched.every((item) => item.url.includes('tracks=all'))).toBe(true);
  expect(box.video.currentTime).toBeGreaterThan(4);
});

/** A browser that starts no unmuted picture without a gesture (Safari, Firefox). */
function refusingUnmuted(box: ReturnType<typeof setup>, mutedToo = false) {
  const video = box.video as FakeVideo & { muted: boolean };
  video.muted = false;
  const play = video.play.bind(video);
  video.play = () =>
    !video.muted || mutedToo
      ? Promise.reject(new DOMException('no gesture', 'NotAllowedError'))
      : play();
  return video;
}

test('a sound run the browser will not start unmuted plays on muted and says the sound is unavailable', async () => {
  const failures: string[] = [];
  const states: string[] = [];
  const box = setup(
    [segment(0, 60, false, AAC)],
    (_start, url) => (url.includes('?') ? bothTracks(60) : file(60)),
    {
      audio: TRANSCODED,
      onAudioFailed: (failure) => failures.push(failure),
      onState: (state) => states.push(state),
    },
  );
  const video = refusingUnmuted(box);
  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await box.playFor(1);

  expect(failures).toEqual(['unsupported']);
  expect(video.muted).toBe(true);
  expect(video.paused).toBe(false);
  expect(states.at(-1)).toBe('playing');
});

test('a seek with sound, its file read a fragment at a time, starts at the moment asked and plays on from it', async () => {
  // The box's answer comes a fragment at a time, as a network gives it: a picture's fragment is
  // in hand with its audio behind it before the next picture's. The pictures before the moment
  // are not put in the buffer (they did, from the file's start, and the playhead stood at the
  // moment with nothing there), as a muted run's are not.
  const streamed = (): ByteStream => {
    const chunks: Uint8Array[] = [new Uint8Array(bothTracks(0))];
    for (let at = 0; at < 60; at += 2) {
      chunks.push(new Uint8Array(recordedFile([at], { withInit: false, endSeconds: at + 2 })));
      chunks.push(new Uint8Array(audioFragment(at, 2)));
    }
    return {
      read: () =>
        new Promise((resolve) => {
          setTimeout(() => {
            resolve(chunks.shift() ?? null);
          }, 20);
        }),
    };
  };
  const box = setup(
    [segment(0, 60, false, AAC), segment(60, 60, false, AAC)],
    (_start, url) => (url.includes('?') ? streamed() : file(60)),
    { audio: TRANSCODED },
    undefined,
    bothBuffered,
  );
  void box.player.seek(T0 + 10 * SECOND);
  await box.settle();
  await playBuffered(box, 2);
  // Out of the buffer, later in the same file: a new source, the file read from its start.
  void box.player.seek(T0 + 41 * SECOND);
  await box.settle();
  await playBuffered(box, 3);

  expect(box.made).toHaveLength(2);
  expect(box.made[1]?.buffer.ranges[0]?.[0]).toBe(40);
  expect(box.video.currentTime).toBeGreaterThan(41);
});

test('a picture the browser will not start even muted is said to be paused, not playing', async () => {
  const states: string[] = [];
  const box = setup(
    [segment(0, 60, false, AAC)],
    (_start, url) => (url.includes('?') ? bothTracks(60) : file(60)),
    { audio: TRANSCODED, onState: (state) => states.push(state) },
  );
  refusingUnmuted(box, true);
  void box.player.seek(T0 + 50 * SECOND);
  await box.settle();
  await vi.advanceTimersByTimeAsync(TICK_MS * 4);

  expect(states.at(-1)).toBe('paused');
});
