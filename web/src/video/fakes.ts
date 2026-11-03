/*
 * Stand-ins for the browser's socket, media source and video element, for tests only: jsdom
 * has no media stack, and the player's rules are about order and time, not about pictures.
 * Nothing in the app imports this file.
 */
import type { WebSocketLike } from './liveStream';
import type { MediaSourceClass, MediaSourceInstance, SourceBufferLike, VideoLike } from './mse';

/** A source buffer that takes one operation at a time and finishes it when the test says so. */
export class FakeBuffer extends EventTarget implements SourceBufferLike {
  updating = false;
  timestampOffset = 0;
  /** The byte length of every append, in order. */
  appended: number[] = [];
  removed: [number, number][] = [];
  types: string[] = [];
  ranges: [number, number][] = [];
  aborted = 0;
  failNext = false;
  /** The most operations that were ever in flight at once; more than one is a bug in the player. */
  overlapping = 0;
  readonly buffered = {
    owner: this as FakeBuffer,
    get length() {
      return this.owner.ranges.length;
    },
    start(index: number) {
      return this.owner.ranges[index]?.[0] ?? NaN;
    },
    end(index: number) {
      return this.owner.ranges[index]?.[1] ?? NaN;
    },
  };

  appendBuffer(bytes: ArrayBuffer) {
    if (this.updating) {
      this.overlapping += 1;
      throw new DOMException('busy', 'InvalidStateError');
    }
    if (this.failNext) {
      this.failNext = false;
      throw new DOMException('full', 'QuotaExceededError');
    }
    // As Chrome does at about 150 MB: what is held and what comes must fit.
    if (this.heldBytes + bytes.byteLength > this.quotaBytes) {
      this.quotaRefusals += 1;
      throw new DOMException('full', 'QuotaExceededError');
    }
    this.updating = true;
    this.appended.push(bytes.byteLength);
    this.pending = { kind: 'append', bytes, offset: this.timestampOffset };
  }

  /** The most bytes the buffer holds; an append past it throws QuotaExceededError. Only with `complete`. */
  quotaBytes = Number.POSITIVE_INFINITY;
  quotaRefusals = 0;
  /** What `complete` appended and has not removed: its stretch and its bytes. */
  held: { start: number; end: number; bytes: number }[] = [];
  get heldBytes(): number {
    return this.held.reduce((sum, item) => sum + item.bytes, 0);
  }
  /** The most bytes ever held at once. */
  peakBytes = 0;

  /** The operation in flight, for `complete`. */
  pending:
    | { kind: 'append'; bytes: ArrayBuffer; offset: number }
    | { kind: 'remove'; start: number; end: number }
    | null = null;

  /**
   * Ends the operation in flight the way a real buffer does with several ranges: an append adds
   * the span `spanOf` gives for its bytes (in the file's own seconds, moved by the offset it was
   * appended with), joined to a range it touches; a removal cuts its stretch out. Returns false
   * when nothing was in flight.
   */
  complete(spanOf: (bytes: ArrayBuffer) => [number, number] | null): boolean {
    const step = this.pending;
    if (!this.updating || step === null) return false;
    this.pending = null;
    let ranges = [...this.ranges];
    if (step.kind === 'append') {
      const span = spanOf(step.bytes);
      if (span) ranges.push([span[0] + step.offset, span[1] + step.offset]);
      const [start, end] = span ? [span[0] + step.offset, span[1] + step.offset] : [-1, -1];
      this.held.push({ start, end, bytes: step.bytes.byteLength });
      this.peakBytes = Math.max(this.peakBytes, this.heldBytes);
    } else {
      // A piece goes when the removal takes its start (a removal ends just before a keyframe,
      // and a piece starts at one); the init segment (no stretch) stays.
      this.held = this.held.filter(
        (item) => item.start < 0 || item.start < step.start || item.start >= step.end,
      );
      ranges = ranges.flatMap(([start, end]): [number, number][] => {
        if (step.end <= start || step.start >= end) return [[start, end]];
        return [
          ...(step.start > start ? [[start, step.start] as [number, number]] : []),
          ...(step.end < end ? [[step.end, end] as [number, number]] : []),
        ];
      });
    }
    ranges.sort((a, b) => a[0] - b[0]);
    const merged: [number, number][] = [];
    for (const range of ranges) {
      const last = merged.at(-1);
      // A browser joins ranges that touch, within a hair.
      if (last && range[0] <= last[1] + 0.002) last[1] = Math.max(last[1], range[1]);
      else merged.push([...range]);
    }
    this.updating = false;
    this.ranges = merged;
    this.dispatchEvent(new Event('updateend'));
    return true;
  }

  remove(start: number, end: number) {
    if (this.updating) {
      this.overlapping += 1;
      throw new DOMException('busy', 'InvalidStateError');
    }
    this.updating = true;
    this.removed.push([start, end]);
    this.pending = { kind: 'remove', start, end };
  }

  changeType(type: string) {
    this.types.push(type);
  }

  abort() {
    this.aborted += 1;
    this.updating = false;
  }

  /** Ends the operation in flight. A range replaces what is buffered; `[]` empties it. */
  finish(range?: [number, number] | []) {
    this.updating = false;
    this.pending = null;
    if (range) this.ranges = range.length === 2 ? [range] : [];
    this.dispatchEvent(new Event('updateend'));
  }

  /** Ends an append the way a real buffer does: it grows by `seconds`. */
  grow(seconds: number) {
    const [start, end] = this.ranges[0] ?? [0, 0];
    this.finish([start, end + seconds]);
  }
}

export class FakeSource extends EventTarget implements MediaSourceInstance {
  readyState = 'closed';
  buffer = new FakeBuffer();
  mimes: string[] = [];
  /** Every live seekable range set, in order; null where it was cleared. */
  liveRanges: ([number, number] | null)[] = [];

  setLiveSeekableRange(start: number, end: number) {
    this.liveRanges.push([start, end]);
  }

  clearLiveSeekableRange() {
    this.liveRanges.push(null);
  }

  addSourceBuffer(mime: string) {
    this.mimes.push(mime);
    return this.buffer;
  }

  open() {
    this.readyState = 'open';
    this.dispatchEvent(new Event('sourceopen'));
  }
}

/** A media source class that remembers every source made from it. */
export function fakeSourceClass(supported: (type: string) => boolean = () => true) {
  const made: FakeSource[] = [];
  class Source extends FakeSource {
    static isTypeSupported = supported;
    constructor() {
      super();
      made.push(this);
    }
  }
  return { Source: Source satisfies MediaSourceClass, made };
}

export class FakeVideo extends EventTarget implements VideoLike {
  seeking = false;
  src = '';
  paused = true;
  plays = 0;
  loads = 0;
  private rate = 1;
  /** As Chromium's: a rate above 16 is refused with NotSupportedError. */
  get playbackRate(): number {
    return this.rate;
  }
  set playbackRate(rate: number) {
    if (rate > 16) throw new DOMException('The rate is not supported.', 'NotSupportedError');
    this.rate = rate;
  }
  /** Present in Safari and Firefox: a seek to the nearest keyframe. A test sets it. */
  fastSeek?: (time: number) => void;
  /** The browser's MediaError after a failure; a test sets it. */
  error: { code: number; message: string } | null = null;
  /** 0 until the test says a frame is decoded; HAVE_CURRENT_DATA (2) and more after. */
  readyState = 0;
  /** Every time the player moved the playhead. */
  seeks: number[] = [];
  /** The media times of the frames presented, in order (see `present`). */
  presented: number[] = [];
  private time = 0;
  private frameCallbacks = new Map<
    number,
    (now: number, metadata: { mediaTime: number }) => void
  >();
  private nextHandle = 0;

  /**
   * As Chrome's: the callback runs once, when the next frame is presented, whether the video
   * is in front or behind another one, playing, or paused after a seek.
   */
  requestVideoFrameCallback(callback: (now: number, metadata: { mediaTime: number }) => void) {
    this.nextHandle += 1;
    this.frameCallbacks.set(this.nextHandle, callback);
    return this.nextHandle;
  }

  cancelVideoFrameCallback(handle: number) {
    this.frameCallbacks.delete(handle);
  }

  /** How many frame callbacks wait; a stopped owner leaves none. */
  get frameCallbacksWaiting(): number {
    return this.frameCallbacks.size;
  }

  /**
   * The browser presents the frame at `mediaTime`: the playhead is there, a frame is decoded,
   * and every waiting frame callback runs once.
   */
  present(mediaTime: number) {
    this.time = mediaTime;
    this.readyState = Math.max(this.readyState, 2);
    this.presented.push(mediaTime);
    const callbacks = [...this.frameCallbacks.values()];
    this.frameCallbacks.clear();
    for (const callback of callbacks) callback(0, { mediaTime });
  }

  /** A seek the player asked for is done: `seeked`, then the frame at `mediaTime` is presented. */
  seeked(mediaTime: number) {
    this.seeking = false;
    this.emit('seeked');
    this.present(mediaTime);
  }

  get currentTime() {
    return this.time;
  }

  set currentTime(value: number) {
    this.seeks.push(value);
    this.time = value;
  }

  /** Playback moving on by itself, which is not a seek. */
  playTo(time: number) {
    this.time = time;
  }

  /**
   * The clock moving on by `seconds` with `edge` buffered and frames of `frame` seconds, as
   * Chrome plays it: a playing video stops where the last buffered frame begins and says
   * `waiting`. It does not play into the last frame. Returns whether it stalled.
   */
  advance(seconds: number, edge: number, frame: number): boolean {
    if (this.paused) return false;
    const limit = edge - frame;
    this.time = Math.max(this.time, Math.min(this.time + seconds, limit));
    if (this.time < limit - 1e-9) return false;
    this.emit('waiting');
    return true;
  }

  removeAttribute(name: string) {
    if (name === 'src') this.src = '';
  }

  load() {
    this.loads += 1;
  }

  play() {
    this.plays += 1;
    this.paused = false;
    return Promise.resolve();
  }

  pause() {
    this.paused = true;
  }

  emit(type: string) {
    this.dispatchEvent(new Event(type));
  }
}

export class FakeSocket implements WebSocketLike {
  binaryType = '';
  onopen: (() => void) | null = null;
  onmessage: ((event: { data: unknown }) => void) | null = null;
  onclose: ((event: { code: number }) => void) | null = null;
  onerror: (() => void) | null = null;
  closed = false;

  constructor(readonly url: string) {}

  close() {
    this.closed = true;
  }

  open() {
    this.onopen?.();
  }

  text(json: object) {
    this.onmessage?.({ data: JSON.stringify(json) });
  }

  binary(bytes: ArrayBuffer | number[]) {
    this.onmessage?.({ data: bytes instanceof ArrayBuffer ? bytes : new Uint8Array(bytes).buffer });
  }

  serverCloses(code: number) {
    this.onclose?.({ code });
  }
}

/** A socket factory that remembers every socket it made. */
export function fakeSockets() {
  const opened: FakeSocket[] = [];
  return {
    opened,
    create: (url: string) => {
      const socket = new FakeSocket(url);
      opened.push(socket);
      return socket;
    },
    /** The socket of the connection with this number, counted from zero; -1 is the newest. */
    at: (index: number) => {
      const socket = opened.at(index);
      if (!socket) throw new Error(`socket ${index} was never opened`);
      return socket;
    },
  };
}

function box(type: string, ...parts: number[][]): number[] {
  const body = parts.flat();
  return [...u32(body.length + 8), ...Array.from(type, (letter) => letter.charCodeAt(0)), ...body];
}

function u32(value: number): number[] {
  return [(value >>> 24) & 255, (value >>> 16) & 255, (value >>> 8) & 255, value & 255];
}

/** One fragment shaped as the media core writes it, with a one-byte picture. */
function fragment(sync: boolean): ArrayBuffer {
  const flags = sync ? 0x02000000 : 0x01010000;
  const trun = [...u32(0x701), ...u32(1), ...u32(100), ...u32(3600), ...u32(5), ...u32(flags)];
  return new Uint8Array([
    ...box(
      'moof',
      box('mfhd', u32(0), u32(1)),
      box(
        'traf',
        box('tfhd', u32(0x020000), u32(1)),
        box('tfdt', u32(0x01000000), u32(0), u32(0)),
        box('trun', trun),
      ),
    ),
    ...box('mdat', [0, 0, 0, 1, sync ? 0x65 : 0x41]),
  ]).buffer;
}

/**
 * A recorded file shaped as the recorder writes one: ftyp, a moov whose sample entry names the
 * codec and whose mdhd gives the timescale, then one fragment per group of pictures, each
 * starting with a keyframe at the given second of the file's own time. `codec` is the avcC's
 * three bytes (profile, compatibility, level). `withInit: false` gives only the fragments, as
 * the tail of a growing file fetched with a range does.
 */
export function recordedFile(
  fragmentSeconds: number[],
  options: {
    codec?: [number, number, number];
    timescale?: number;
    withInit?: boolean;
    /** Where the last fragment ends. */
    endSeconds?: number;
    /** Bytes of picture in each fragment beyond the one there always is, to make a file big. */
    pictureBytes?: number;
  } = {},
): ArrayBuffer {
  const [profile, compatibility, level] = options.codec ?? [0x64, 0x00, 0x1f];
  const timescale = options.timescale ?? 90_000;
  const init = [
    ...box('ftyp', [105, 115, 111, 54]),
    ...box(
      'moov',
      box(
        'trak',
        box(
          'mdia',
          box('mdhd', u32(0), u32(0), u32(0), u32(timescale), u32(0), u32(0)),
          box(
            'minf',
            box(
              'stbl',
              box(
                'stsd',
                u32(0),
                u32(1),
                box(
                  'avc1',
                  new Array<number>(78).fill(0),
                  box('avcC', [1, profile, compatibility, level, 0xff]),
                ),
              ),
            ),
          ),
        ),
      ),
    ),
  ];
  const fragments = fragmentSeconds.flatMap((seconds, index) => {
    const ticks = Math.round(seconds * timescale);
    // The one sample lasts until the next fragment, or the end of the file.
    const until = fragmentSeconds[index + 1] ?? options.endSeconds ?? seconds + 3600 / timescale;
    const duration = Math.max(1, Math.round((until - seconds) * timescale));
    const trun = [
      ...u32(0x701),
      ...u32(1),
      ...u32(100),
      ...u32(duration),
      ...u32(5),
      ...u32(0x02000000),
    ];
    return [
      ...box(
        'moof',
        box('mfhd', u32(0), u32(index + 1)),
        box(
          'traf',
          box('tfhd', u32(0x020000), u32(1)),
          box('tfdt', u32(0x01000000), u32(Math.floor(ticks / 2 ** 32)), u32(ticks >>> 0)),
          box('trun', trun),
        ),
      ),
      ...box('mdat', [0, 0, 0, 1, 0x65], new Array<number>(options.pictureBytes ?? 0).fill(0)),
    ];
  });
  return new Uint8Array([...(options.withInit === false ? [] : init), ...fragments]).buffer;
}

/**
 * The stretch a piece of a `recordedFile` covers, in seconds of its file: from its `tfdt` for
 * the length of its one sample. Null for an init segment. For `FakeBuffer.complete`.
 */
export function pieceSpan(bytes: ArrayBuffer, timescale = 90_000): [number, number] | null {
  const view = new DataView(bytes);
  const name = (at: number) => String.fromCharCode(...new Uint8Array(bytes, at, 4));
  let start: number | null = null;
  let duration: number | null = null;
  for (let at = 0; at + 8 <= bytes.byteLength; at++) {
    if (name(at + 4) === 'tfdt' && start === null) {
      start = Number(view.getBigUint64(at + 12)) / timescale;
    }
    if (name(at + 4) === 'trun' && duration === null)
      duration = view.getUint32(at + 20) / timescale;
    if (start !== null && duration !== null) return [start, start + duration];
  }
  return null;
}

export const keyframe = () => fragment(true);
export const deltaFrame = () => fragment(false);
/** Stands for the init segment: boxes, and no fragment among them. */
export const initSegment = () =>
  new Uint8Array([...box('ftyp', [105, 115, 111, 54]), ...box('moov', [0, 0, 0, 0])]).buffer;

/**
 * A socket factory for the Live screen: the tiles' sockets in `opened`, and the events socket the
 * grid timeline's marks listen on kept apart in `events`, so a count of streams counts streams.
 */
export function fakeTileSockets() {
  const tiles = fakeSockets();
  const events = fakeSockets();
  return {
    ...tiles,
    events: events.opened,
    create: (url: string) =>
      url.endsWith('/events/stream') ? events.create(url) : tiles.create(url),
  };
}
