/*
 * Plays recordings from a moment on (decision D8): the server's segment files as they are,
 * each placed on the player's timeline by its start time, through the same MsePlayer the live
 * tiles use.
 *
 * One seek is one "run". It takes the segment that holds the moment as the origin of a new
 * media source's timeline, so the player's time is wall-clock time minus that origin across
 * files and across holes. A newer seek ends the run before it: its requests are aborted and
 * what they bring is dropped.
 *
 * A file is read as it arrives and cut into pieces at its fragments (FragmentSplitter): the
 * init segment, then one piece per group of pictures. Pieces go into the source buffer one at a
 * time, and only while less than AHEAD_SECONDS is buffered ahead of the playhead; the rest of
 * the file waits in memory. So the source buffer stays short whatever the bitrate (Chrome
 * refuses more than about 150 MB in one, and a minute of an 18 Mbit/s main stream is 128 MB),
 * and the first picture after a seek comes with the first piece, not after the whole file.
 * Pieces wholly before the moment asked for are never appended.
 *
 * The rules, in seconds of video:
 * - The next file is fetched when the pieces in hand are all appended and less than
 *   AHEAD_SECONDS is buffered ahead: at most one file is held in memory.
 * - Behind the playhead KEEP_BEHIND_SECONDS are kept; older video is removed in steps of at
 *   least TRIM_SLACK_SECONDS, up to just before the start of a piece, which in a recorded file
 *   always starts with a keyframe. A full buffer makes room the same way.
 * - A seek to a moment already buffered only moves the playhead.
 * - Within SKIP_WITHIN_SECONDS of the end of a buffered stretch that is not the last, the
 *   playhead jumps to the next one. A jump over more than NOTE_GAP_SECONDS is told (`onNote`),
 *   unless the stretch is a file already told as removed.
 * - A file the server no longer has (404: retention removed it after the list was read) is a
 *   hole, told once as removed. 401 ends playback and says the session is gone. Other failures
 *   are tried FETCH_ATTEMPTS times with growing waits, then playback fails and says why.
 * - Caught up with the segment still being written, the player asks the segment LISTING again
 *   every FOLLOW_POLL_MS. It asks for the rest of the file (by range) only when the listing
 *   says the file grew, and moves on to the next segment once the listing says the file is
 *   closed. After FOLLOW_POLLS listings with nothing new it calls it the end.
 * - At the end of what is buffered with more to come (the segment being written, or a slow
 *   network), the video waits, paused, until CUSHION_SECONDS (or one and a half groups of
 *   pictures) are buffered, then plays: following the newest footage it stays that far behind
 *   instead of stalling at every new fragment.
 */
import type { RecordedSegment } from '../api/types';
import { canPlay, mediaSourceClass, mimeType } from './codecs';
import { onNextFrame } from './firstFrame';
import {
  FragmentSplitter,
  fileTimescale,
  fileTracks,
  fragmentStarts,
  fragmentTrack,
} from './fragment';
import { MsePlayer, type MediaSourceClass, type VideoLike } from './mse';
import {
  codecOfInit,
  nextToFetch,
  offsetSeconds,
  place,
  startAt,
  subtract,
  type Placed,
  type Span,
} from './playbackSchedule';

export type PlaybackState =
  | 'idle'
  | 'loading'
  | 'playing'
  | 'paused'
  /** Caught up with the segment being written; more is asked for. */
  | 'caughtUp'
  | 'ended'
  | 'nothing'
  | 'unsupported'
  | 'failed';

/** Something the viewer should be told that is not a state: playback went on, but not as asked. */
export type PlaybackNote =
  /** A hole in the footage was skipped during playback. */
  | { kind: 'skipped'; fromMs: number; toMs: number }
  /** A file was gone when it was fetched (retention removed it); its stretch was skipped. */
  | { kind: 'removed'; fromMs: number; toMs: number }
  /** There was no footage at the moment asked for; playback began at the next. */
  | { kind: 'later'; askedMs: number; atMs: number };

/** A <video> as the player of recordings uses it. */
export interface RecordedVideo extends VideoLike {
  readonly paused: boolean;
  /** Muted: a browser plays a muted picture by itself, an unmuted one only after a gesture. */
  muted?: boolean;
  /** Seeks to the nearest keyframe, fast; some browsers (Safari, Firefox) have it. */
  fastSeek?: (time: number) => void;
}

/**
 * Where a preview of the picture at `seconds` lands: the start of the group of pictures that
 * holds it (the last keyframe at or before it), which the picture shows without decoding forward.
 * Without a keyframe known before it, the moment itself.
 */
export function snapToKeyframe(keyframes: readonly number[], seconds: number): number {
  let best: number | null = null;
  for (const time of keyframes) {
    if (time <= seconds && (best === null || time > best)) best = time;
  }
  return best ?? seconds;
}

/**
 * A preview seek in the buffer is done when the video says so, or after this long: less than a
 * slow seek (previewSeeker.ts), so that a video that does not say it is not taken for a slow one.
 */
export const PREVIEW_SEEKED_TIMEOUT_MS = 250;
/** The length of a group of pictures taken when the run has not seen one yet. */
const DEFAULT_KEYFRAME_SECONDS = 2;

/** A request for a file failed with this HTTP status. */
export class RecordingFetchError extends Error {
  constructor(readonly status: number) {
    super(`The recording could not be fetched (${status}).`);
    this.name = 'RecordingFetchError';
  }
}

/**
 * Recordings cannot be had from here at all (the demo build has none): said at once, not tried
 * again.
 */
export class RecordingsUnavailable extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'RecordingsUnavailable';
  }
}

export interface FetchBytesInit {
  signal: AbortSignal;
  /** Fetch from this byte on: the rest of a file that grew since part of it was fetched. */
  from?: number;
  /** More headers for the request (a share's token, which is never in an address). */
  headers?: Readonly<Record<string, string>>;
}

/** A file's bytes as they arrive; null at the end. */
export interface ByteStream {
  read(): Promise<Uint8Array | null>;
  /**
   * For a view followed by `after` (D19): the server's `Bullseye-Fragments`, how many top-level
   * fragments of the file it has served up to the end of this answer: the `after` to go on with.
   */
  fragments?: number;
  /**
   * The server's `Bullseye-Audio: silent`: a view with sound whose file had none to give (none
   * recorded, expired, or not convertible), so its audio track is silence.
   */
  silent?: boolean;
}

/**
 * The view of a segment that carries its sound (D19): both tracks, the audio in one format for
 * the whole run. `after`: only the fragments after that many (the view has no Range).
 */
export interface RecordingView {
  tracks: 'all';
  audio: string;
  after?: number;
}

/** A file, whole or as a stream. The browser's fetch streams; a test may hand the whole file. */
export type FetchBytes = (url: string, init: FetchBytesInit) => Promise<ArrayBuffer | ByteStream>;

export interface RecordedPlayerOptions {
  video: RecordedVideo;
  /** The browser's media source class; the default is the browser's own. */
  mediaSource?: MediaSourceClass | null;
  /** The segments that overlap a range, from the API. */
  segments: (fromMs: number, toMs: number) => Promise<RecordedSegment[]>;
  /** Where the next footage at or after a moment starts, for a hole longer than a listing; null when there is none. */
  nextFootage?: (afterMs: number) => Promise<number | null>;
  /** A segment's file; with `view`, the view that carries its sound (`ApiClient.recordingUrl`). */
  url: (segment: RecordedSegment, view?: RecordingView) => string;
  /**
   * The sound of the run, in the one format asked of every segment (`recordedFormatFor`): `audio`
   * is the view's `audio=` (`aac@16000/1`), `mime` the audio's own MSE type. With it, every file
   * is fetched through the both-tracks view into one SourceBuffer that names both codecs, and a
   * growing file is followed by `after`. Without it, the requests are exactly those of a player
   * without sound.
   */
  audio?: { audio: string; mime: string };
  /**
   * The browser does not take the picture's codec and the sound's in one SourceBuffer: the player
   * plays on muted, every file through its plain view, as a player without `audio`.
   */
  onAudioFailed?: (failure: 'unsupported') => void;
  fetchBytes?: FetchBytes;
  onState: (state: PlaybackState, detail?: string) => void;
  /** The wall-clock time of the picture on screen, a few times a second while there is one. */
  onTime: (timeMs: number) => void;
  onNote?: (note: PlaybackNote) => void;
  /** A segment's file answered: the segment's start (ms) and how long the answer took (ms). For the stats overlay. */
  onFetched?: (startMs: number, fetchMs: number) => void;
  /** The server answered 401: the session ended. */
  onSessionLost?: () => void;
  /** One line of what the player did on its own that a report may need (a stuck video moved on). */
  onDiagnostic?: (line: string) => void;
  /**
   * A preview that has to fetch another file tears the media source down, and the picture with
   * it: this is told to hold the last frame (`true`, before it goes) until the new source has
   * its first picture (`false`).
   */
  holdPicture?: (on: boolean) => void;
  /**
   * The player replaces one whose last frame the tile holds (`holdPicture(true)` was told): it
   * lets that frame go with its own first picture.
   */
  holdingPicture?: boolean;
  /**
   * Other byte limits than BUFFER_BUDGET_BYTES and MAX_IN_HAND_BYTES, for tests; and how much is
   * kept behind the playhead instead of KEEP_BEHIND_SECONDS (a looping preview keeps its whole
   * clip, so that a loop seeks within the buffer). The byte budget still caps what is kept.
   */
  limits?: { bufferBytes?: number; inHandBytes?: number; keepBehindSeconds?: number };
}

/** The fastest a video element is asked to play: Chromium refuses a playbackRate above it. */
export const MAX_DECODED_RATE = 16;

/** The rate the video plays at for a speed: the speed, at most MAX_DECODED_RATE. */
export function decodedRate(speed: number): number {
  return Math.min(speed, MAX_DECODED_RATE);
}

/** How much footage is listed at a time, from the moment asked for on. */
export const WINDOW_MS = 10 * 60_000;
export const AHEAD_SECONDS = 20;
/**
 * How much picture is read ahead of the playhead at a playback rate: AHEAD_SECONDS of real time,
 * so a faster rate reads in proportion (at 16x the playhead eats 20 s of picture in little more
 * than a second). Slower rates keep the 1x amount. The byte budget still caps it.
 */
export function aheadSecondsAt(rate: number): number {
  return AHEAD_SECONDS * Math.max(1, rate);
}
export const KEEP_BEHIND_SECONDS = 30;
export const TRIM_SLACK_SECONDS = 10;
export const SKIP_WITHIN_SECONDS = 0.15;
export const NOTE_GAP_SECONDS = 1;
/** A playing video that has not moved for this long, at a picture, on the last frame of a stretch with more after it, is stuck there. */
export const STUCK_MS = 1000;
/** The last frame of a stretch is taken to last as long as this at most (the box's was 2.4 s): a stall further from the end is a decoder stall, not a frozen last frame. */
const LAST_FRAME_MAX_SECONDS = 5;
/**
 * A sound run whose picture is in the buffer past the playhead, with nothing playable there for
 * this long, lacks the sound beside it (one buffer plays only where both tracks are): it plays on muted.
 */
export const SOUNDLESS_MS = 3000;
export const TICK_MS = 250;
export const FETCH_ATTEMPTS = 3;
/** The wait before the second attempt; it doubles for each one after. */
export const RETRY_WAIT_MS = 1000;
/** How often the listing is asked again while following the segment being written. */
export const FOLLOW_POLL_MS = 1000;
export const FOLLOW_POLLS = 30;
/** A removal ends this far before a keyframe, so that rounding never takes the keyframe with it. */
const KEYFRAME_GUARD_SECONDS = 0.001;
/** The playhead this close to the end of what is buffered is at the end. */
const AT_END_SECONDS = 0.3;
/**
 * Caught at the end of what is buffered, the player waits for this much (or one and a half
 * groups of pictures, if more) before it plays on. Following the segment being written, that is
 * what keeps it from stalling at every new fragment.
 */
export const CUSHION_SECONDS = 3;
/**
 * The most bytes the player puts into its source buffer: well under the about 150 MB Chrome
 * takes in one. Over it, it keeps less behind the playhead and waits to append.
 */
export const BUFFER_BUDGET_BYTES = 96 * 1024 * 1024;
/** Trimming for the budget starts this much below it, so that an append need not wait. */
const BUDGET_SLACK = 1 / 6;
/** Kept behind the playhead however tight the budget. */
export const MIN_BEHIND_SECONDS = 5;
/** Appended past the budget all the same when less than this is buffered ahead. */
const MIN_AHEAD_SECONDS = 2;
/** Pieces read and not yet appended, at most: beyond this the network waits. */
export const MAX_IN_HAND_BYTES = 16 * 1024 * 1024;

/** The browser's fetch, as a stream, with a range for the rest of a growing file. */
export async function fetchWhole(url: string, init: FetchBytesInit): Promise<ByteStream> {
  const from = init.from ?? 0;
  const response = await fetch(url, {
    signal: init.signal,
    headers: {
      Accept: 'video/mp4',
      ...init.headers,
      ...(from > 0 ? { Range: `bytes=${from}-` } : {}),
    },
  });
  // Asked from the end of the file: nothing new yet.
  if (response.status === 416) return { read: () => Promise.resolve(null) };
  if (!response.ok) throw new RecordingFetchError(response.status);
  const counted = Number.parseInt(response.headers.get('Bullseye-Fragments') ?? '', 10);
  const fragments = {
    ...(Number.isFinite(counted) ? { fragments: counted } : {}),
    ...(response.headers.get('Bullseye-Audio')?.toLowerCase() === 'silent' ? { silent: true } : {}),
  };
  const body = response.body;
  if (!body) {
    const whole = new Uint8Array(await response.arrayBuffer());
    let given = false;
    return {
      ...fragments,
      read: () => {
        const chunk = given ? null : whole;
        given = true;
        return Promise.resolve(chunk);
      },
    };
  }
  const reader = body.getReader();
  // A server that ignores the range sends the whole file again: what was had is skipped.
  let skip = from > 0 && response.status === 200 ? from : 0;
  return {
    ...fragments,
    async read() {
      for (;;) {
        const { done, value } = await reader.read();
        if (done) return null;
        if (skip >= value.length) {
          skip -= value.length;
          continue;
        }
        const chunk = skip > 0 ? value.subarray(skip) : value;
        skip = 0;
        return chunk;
      }
    },
  };
}

/** The type of one SourceBuffer for a picture of `videoCodec` and the sound of `audioMime`. */
function bothTracks(videoCodec: string, audioMime: string): string {
  const audio = /codecs="([^"]+)"/.exec(audioMime)?.[1];
  return mimeType(audio === undefined ? videoCodec : `${videoCodec}, ${audio}`);
}

function asStream(file: ArrayBuffer | ByteStream): ByteStream {
  if (!(file instanceof ArrayBuffer)) return file;
  let given = false;
  return {
    read: () => {
      const chunk = given || file.byteLength === 0 ? null : new Uint8Array(file);
      given = true;
      return Promise.resolve(chunk);
    },
  };
}

const isAbort = (error: unknown) => error instanceof DOMException && error.name === 'AbortError';

/** Waits, unless the signal ends the wait first. */
function pause(ms: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve, reject) => {
    if (signal.aborted) {
      reject(new DOMException('aborted', 'AbortError'));
      return;
    }
    const timer = setTimeout(() => {
      signal.removeEventListener('abort', onAbort);
      resolve();
    }, ms);
    const onAbort = () => {
      clearTimeout(timer);
      reject(new DOMException('aborted', 'AbortError'));
    };
    signal.addEventListener('abort', onAbort, { once: true });
  });
}

/** Thrown inside a run that a newer seek or a stop has ended. */
class Superseded extends Error {}

/** Ends playback with this state, already said. */
class Finished extends Error {}

/** A piece of a file, in hand and not yet appended. */
interface Piece {
  bytes: ArrayBuffer;
  item: Placed;
  /** The init segment of its file. */
  init: boolean;
  /** Where it starts on the player's timeline; null for an init segment. */
  startS: number | null;
  /** A fragment of the audio track of a both-tracks view: no keyframe of the picture. */
  audio: boolean;
}

interface FileState {
  /** Bytes of the file read so far. */
  bytes: number;
  timescale: number | null;
  /**
   * For a view followed by `after`: the file's size in the listing when it was last fetched (the
   * view's bytes are not the file's, so they say nothing of its growth), and the fragments had.
   */
  listedBytes: number;
  fragments: number;
  /** For a both-tracks view: its tracks (`fileTracks`), the video's first. */
  tracks: { id: number; timescale: number | null }[];
}

interface Run {
  id: number;
  abort: AbortController;
  originMs: number;
  placed: Placed[];
  /** Everything up to here, wall-clock time, is in hand or was skipped. */
  fetchedThroughMs: number;
  /** Files read in part (the one being written), by start. */
  files: Map<number, FileState>;
  /** Pieces in hand, in order, not yet appended. */
  queue: Piece[];
  /** Where pieces start, in seconds of the player's timeline: places a removal may end. */
  keyframes: number[];
  /** A file is being read. */
  loading: boolean;
  /** A piece is going into the buffer. */
  appending: boolean;
  /** The moment asked for, on the player's timeline, until playback starts there. */
  targetS: number | null;
  askedMs: number;
  /** No listing or fetch before this time (Date.now()), while following the segment being written. */
  idleUntil: number;
  polls: number;
  ended: boolean;
  timer: ReturnType<typeof setInterval> | null;
  said: PlaybackState | null;
  source: MediaSourceClass;
  /** The stretches of files told as removed, wall-clock time. */
  removed: Span[];
  /** The item whose offset the source buffer has. */
  offsetFor: number | null;
  /** Resolves the seek's promise once playback started or ended. */
  settle: () => void;
  /** Paused at the end of what is buffered until a cushion has gathered (see `cushionSeconds`). */
  cushion: boolean;
  /** The length of the last piece: one group of pictures. */
  pieceSeconds: number;
  /** The pieces in the source buffer: where each starts and its bytes. */
  inBuffer: { startS: number; bytes: number }[];
  /** A read that waits for the pieces in hand to go into the buffer. */
  drained: (() => void)[];
  /** A preview stopped reading after the first pictures: this run holds no more than those. */
  capped: boolean;
  /** Where the playhead was at the last tick, and when it last moved (Date.now()): a stuck video is found by them. */
  lastAt: number;
  movedAt: number;
  /** An init segment with both tracks was handed to the buffer: it takes no picture-only one now. */
  sounded: boolean;
  /** Since when (Date.now()) the sound run's picture is buffered past the playhead with nothing playable there; null while it plays. */
  soundlessSince: number | null;
  /** The end of what the buffer could play at the last tick: more of it starts the wait over. */
  soundlessEnd: number;
  /** The files fetched through the view with sound, by start: true for those that came silent (`Bullseye-Audio`). */
  soundFiles: Map<number, boolean>;
}

const bytesOf = (items: readonly { bytes: number }[]) =>
  items.reduce((sum, item) => sum + item.bytes, 0);

export class RecordedPlayer {
  private mse: MsePlayer | null = null;
  private mime: string | null = null;
  private runs = 0;
  private run: Run | null = null;
  private userPaused = false;
  /** Held by `hold`: paused, but not by the viewer. */
  private held = false;
  private suspended: { timeMs: number } | null = null;
  /** A preview has handed the last frame to `holdPicture` and waits for the new source to show one. */
  private previewHeld = false;
  /** Gives up the wait for the new source's first frame (see `releasePictureAtFirstFrame`). */
  private cancelFrameWait: (() => void) | null = null;
  /** The wait for that frame is slow: the picture says it is loading, over the frame it holds. */
  private frameSlow = false;
  /** Showing a preview: only the first pictures of a file are fetched. */
  private previewing = false;
  /** The moment the last preview asked for. */
  private lastPreviewMs: number | null = null;
  private rate = 1;
  /** The browser turned down picture and sound in one buffer: the player plays muted from then on. */
  private muted = false;

  constructor(private readonly options: RecordedPlayerOptions) {
    this.previewHeld = options.holdingPicture === true;
  }

  private budget(): number {
    return this.options.limits?.bufferBytes ?? BUFFER_BUDGET_BYTES;
  }

  /** The sound asked for, unless this browser turned it down (`onAudioFailed`). */
  private get sound(): { audio: string; mime: string } | undefined {
    return this.muted ? undefined : this.options.audio;
  }

  /** A sound run's view has no Range (D19): a growing file is followed by `after`. */
  private byAfter(): boolean {
    return this.sound !== undefined;
  }

  /** The wall-clock time on screen, or null when nothing plays. */
  get timeMs(): number | null {
    return this.run === null ? null : this.run.originMs + this.options.video.currentTime * 1000;
  }

  /**
   * The wall-clock time of the frame on screen, exactly (not as of the last tick), or null until
   * the first picture of a run is up: before it the playhead says nothing of the moment asked for.
   */
  get pictureTimeMs(): number | null {
    return this.run === null || this.run.targetS !== null ? null : this.timeMs;
  }

  /** Plays from `timeMs`: at once when it is buffered, otherwise after fetching its file. */
  async seek(timeMs: number): Promise<void> {
    this.suspended = null;
    this.held = false;
    this.previewing = false;
    this.lastPreviewMs = null;
    const run = this.run;
    // Only a run that is still going: after a failure its timer is gone, and a new run starts.
    // (A run that a preview cut short has only its first pictures: it is fetched again.)
    if (
      run &&
      run.timer !== null &&
      !run.capped &&
      this.mse &&
      !this.mse.failed &&
      this.inBuffer(run, timeMs)
    ) {
      this.options.video.currentTime = (timeMs - run.originMs) / 1000;
      run.ended = false;
      run.polls = 0;
      run.idleUntil = 0;
      this.options.onTime(timeMs);
      if (!this.userPaused) this.play();
      this.say(run, this.userPaused ? 'paused' : 'playing', true);
      return;
    }
    await this.fullSeek(timeMs);
  }

  /**
   * Shows the picture near `timeMs` without playing: a preview while the viewer drags the time
   * scroller's handle. The picture is paused (not the viewer's pause: the next `seek` plays again
   * unless they had paused) and lands on a keyframe, which is cheap: `fastSeek` where the browser
   * has it, else the keyframe the buffer knows. A moment outside the buffer fetches its file as a
   * seek does, the last frame held meanwhile (`holdPicture`). Settles when the picture is there.
   */
  async previewSeek(timeMs: number): Promise<void> {
    this.suspended = null;
    this.held = true;
    this.previewing = true;
    const video = this.options.video;
    video.pause();
    const run = this.run;
    // The same group of pictures as the last preview is on screen already: nothing to fetch or move.
    const interval = (run?.pieceSeconds || DEFAULT_KEYFRAME_SECONDS) * 1000;
    if (this.lastPreviewMs !== null && Math.abs(timeMs - this.lastPreviewMs) < interval) return;
    this.lastPreviewMs = timeMs;
    if (run && run.timer !== null && this.mse && !this.mse.failed && this.inBuffer(run, timeMs)) {
      const seconds = snapToKeyframe(run.keyframes, (timeMs - run.originMs) / 1000);
      if (Math.abs(video.currentTime - seconds) < 1e-3) return;
      const landed = new Promise<void>((resolve) => {
        const done = () => {
          clearTimeout(timer);
          video.removeEventListener('seeked', done);
          resolve();
        };
        const timer = setTimeout(done, PREVIEW_SEEKED_TIMEOUT_MS);
        video.addEventListener('seeked', done);
      });
      if (typeof video.fastSeek === 'function') video.fastSeek(seconds);
      else video.currentTime = seconds;
      this.options.onTime(run.originMs + seconds * 1000);
      await landed;
      return;
    }
    if (!this.previewHeld && this.run) {
      this.previewHeld = true;
      this.options.holdPicture?.(true);
    }
    await this.fullSeek(timeMs);
  }

  /** Lets go of the held frame, now that a picture of the new source is up (or the player ends). */
  private releasePicture(): void {
    this.cancelFrameWait?.();
    this.cancelFrameWait = null;
    this.frameSlow = false;
    if (!this.previewHeld) return;
    this.previewHeld = false;
    this.options.holdPicture?.(false);
  }

  /**
   * The new source is in and placed: the held frame goes with the first picture the element
   * presents, not before it (an element shows nothing between its source and its first frame).
   */
  private releasePictureAtFirstFrame(run: Run): void {
    if (!this.previewHeld) return;
    this.cancelFrameWait?.();
    this.frameSlow = false;
    this.cancelFrameWait = onNextFrame(
      this.options.video,
      () => {
        this.cancelFrameWait = null;
        const slow = this.frameSlow;
        this.releasePicture();
        if (slow && this.run === run) this.say(run, this.userPaused ? 'paused' : 'playing', true);
      },
      // No frame yet: the old frame stays, and the picture says it is loading. It is let go
      // when a frame shows, or when the player stops or fails.
      () => {
        this.frameSlow = true;
        if (this.run === run) this.say(run, 'loading', true);
      },
    );
  }

  pause(): void {
    this.userPaused = true;
    this.options.video.pause();
    if (this.run) this.say(this.run, 'paused');
  }

  /**
   * Stops the picture where it is without it being the viewer's pause: for a moment picked
   * where there is no footage. The next seek plays again (unless the viewer had paused).
   */
  hold(): void {
    if (!this.run) return;
    this.held = true;
    this.options.video.pause();
  }

  resume(): void {
    this.userPaused = false;
    this.held = false;
    this.previewing = false;
    if (this.suspended) {
      void this.seek(this.suspended.timeMs);
      return;
    }
    if (!this.run) return;
    this.run.cushion = false;
    this.play();
    this.tick(this.run);
  }

  get paused(): boolean {
    return this.userPaused;
  }

  /**
   * Lets go of the media source and every request, keeping the moment on screen, for a tab
   * that is hidden. `wake` plays on from there.
   */
  suspend(): void {
    const timeMs = this.timeMs;
    if (timeMs === null) return;
    this.end();
    this.suspended = { timeMs };
  }

  wake(): void {
    if (!this.suspended) return;
    void this.seek(this.suspended.timeMs);
  }

  /** Stops for good: aborts every request, removes every timer, releases the media source. */
  stop(): void {
    this.suspended = null;
    this.previewing = false;
    this.lastPreviewMs = null;
    this.end();
    this.releasePicture();
  }

  private end(): void {
    this.runs += 1;
    // The wait for a frame was for this run's source; a new run waits for its own.
    this.cancelFrameWait?.();
    this.cancelFrameWait = null;
    this.frameSlow = false;
    const run = this.run;
    if (run) {
      run.abort.abort();
      if (run.timer !== null) clearInterval(run.timer);
      run.queue.length = 0;
      this.release(run);
      run.settle();
    }
    this.run = null;
    this.options.video.removeEventListener('waiting', this.onWaiting);
    this.mse?.stop();
    this.mse = null;
    this.mime = null;
  }

  /**
   * How fast the picture plays, 1 for real time. Kept across seeks: a new source starts at 1. The
   * video plays at most at MAX_DECODED_RATE, which is all a browser takes (32× and above are a
   * walk of keyframes, `keyframeWalk.ts`, not this player's).
   */
  setRate(rate: number): void {
    this.rate = rate;
    this.options.video.playbackRate = decodedRate(rate);
  }

  get speed(): number {
    return this.rate;
  }

  private play(): void {
    const rate = decodedRate(this.rate);
    if (this.options.video.playbackRate !== rate) this.options.video.playbackRate = rate;
    const video = this.options.video;
    video.play().catch((error: unknown) => {
      this.options.onDiagnostic?.(`the video refused to play: ${String(error)}`);
      if ((error as { name?: unknown } | null)?.name !== 'NotAllowedError') return;
      // The browser starts no unmuted picture outside a gesture (Safari, Firefox: the sound run
      // plays after its fetch, long after the speaker's click). The picture is never lost over
      // sound: it plays on muted, and the sound is said unavailable.
      if (this.sound !== undefined && video.muted === false) {
        video.muted = true;
        this.options.onAudioFailed?.('unsupported');
        video.play().catch(() => {
          this.refused();
        });
        return;
      }
      this.refused();
    });
  }

  /** The browser plays nothing without a gesture: the player says it is paused, as it is. */
  private refused(): void {
    if (this.run === null || this.userPaused) return;
    this.userPaused = true;
    this.say(this.run, 'paused');
  }

  private say(run: Run, state: PlaybackState, always = false): void {
    if (!always && run.said === state) return;
    run.said = state;
    this.options.onState(state);
  }

  private inBuffer(run: Run, timeMs: number): boolean {
    const ranges = this.mse?.buffered;
    if (!ranges) return false;
    const at = (timeMs - run.originMs) / 1000;
    for (let index = 0; index < ranges.length; index++) {
      if (at >= ranges.start(index) && at < ranges.end(index) - AT_END_SECONDS) return true;
    }
    return false;
  }

  private async fullSeek(timeMs: number): Promise<void> {
    // A seek to a time that is not buffered replaces the media source, and the picture goes
    // with it: the frame on screen is held (told before it goes) until the new source shows one.
    if (!this.previewHeld && this.run) {
      this.previewHeld = true;
      this.options.holdPicture?.(true);
    }
    this.end();
    const id = this.runs;
    const { onState } = this.options;
    const Source =
      this.options.mediaSource === undefined ? mediaSourceClass() : this.options.mediaSource;
    if (Source === null) {
      this.releasePicture();
      onState('unsupported');
      return;
    }
    onState('loading');
    const abort = new AbortController();
    const current = () => {
      if (id !== this.runs) throw new Superseded();
    };

    try {
      let placed = place(await this.options.segments(timeMs - 60_000, timeMs + WINDOW_MS));
      current();
      let begin = startAt(placed, timeMs);
      // Asked once more when the footage it named is not listed: that answer can be out of date
      // (retention removed the footage after the timeline was drawn), and asked from there it
      // is the box's. Never a third time, so it cannot go round.
      for (
        let ask = 0, from = timeMs;
        begin === null && this.options.nextFootage && ask < 2;
        ask++
      ) {
        const next = await this.options.nextFootage(from);
        current();
        if (next === null || next < from || (ask > 0 && next === from)) break;
        placed = place(await this.options.segments(next, next + WINDOW_MS));
        current();
        begin = startAt(placed, next);
        from = next;
      }
      if (begin === null) {
        this.releasePicture();
        onState('nothing');
        return;
      }
      if (begin.atMs > timeMs + 1000) {
        this.options.onNote?.({ kind: 'later', askedMs: timeMs, atMs: begin.atMs });
      }

      const originMs = placed[begin.index]?.startMs ?? begin.atMs;
      let settle: () => void = () => undefined;
      const started = new Promise<void>((resolve) => {
        settle = resolve;
      });
      const run: Run = {
        id,
        abort,
        originMs,
        placed,
        fetchedThroughMs: originMs,
        files: new Map(),
        queue: [],
        keyframes: [],
        loading: false,
        appending: false,
        targetS: (begin.atMs - originMs) / 1000,
        askedMs: begin.atMs,
        idleUntil: 0,
        polls: 0,
        ended: false,
        timer: null,
        said: 'loading',
        source: Source,
        removed: [],
        offsetFor: null,
        settle,
        cushion: false,
        pieceSeconds: 0,
        inBuffer: [],
        drained: [],
        capped: false,
        lastAt: Number.NaN,
        movedAt: Date.now(),
        sounded: false,
        soundlessSince: null,
        soundlessEnd: Number.NEGATIVE_INFINITY,
        soundFiles: new Map(),
      };
      this.run = run;
      this.mse = new MsePlayer(this.options.video, Source, {
        onFailed: (reason) => {
          if (this.run === run) this.fail(run, reason);
        },
        keyframeAtOrBefore: (seconds) =>
          run.keyframes.filter((time) => time <= seconds).at(-1) ?? null,
      });
      this.options.video.addEventListener('waiting', this.onWaiting);
      run.timer = setInterval(() => {
        this.tick(run);
      }, TICK_MS);
      this.fill(run);
      await started;
    } catch (error) {
      if (error instanceof Superseded || error instanceof Finished || isAbort(error)) return;
      if (id !== this.runs) return;
      const run = this.run;
      if (run) this.fail(run, error instanceof Error ? error.message : undefined);
      else onState('failed', error instanceof Error ? error.message : undefined);
    }
  }

  private fail(run: Run, detail?: string): void {
    if (this.run !== run) return;
    if (run.timer !== null) clearInterval(run.timer);
    run.timer = null;
    run.abort.abort();
    run.queue.length = 0;
    this.release(run);
    run.said = 'failed';
    this.options.onState('failed', detail);
    this.releasePicture();
    run.settle();
  }

  /** Lets a read that waits for room go on (to find its run over, or to read more). */
  private release(run: Run): void {
    const waiting = run.drained;
    run.drained = [];
    for (const resolve of waiting) resolve();
  }

  private readonly onWaiting = (): void => {
    if (this.run) this.tick(this.run);
  };

  private isOver(run: Run): boolean {
    return this.run !== run || run.timer === null;
  }

  /** Opens a file, or the rest of one, trying again on failures that may pass. */
  private async open(run: Run, url: string, from: number): Promise<ByteStream | 'gone'> {
    const fetchBytes = this.options.fetchBytes ?? fetchWhole;
    for (let attempt = 1; ; attempt++) {
      try {
        return asStream(
          await fetchBytes(url, { signal: run.abort.signal, from: from > 0 ? from : undefined }),
        );
      } catch (error) {
        if (isAbort(error) || run.abort.signal.aborted) throw new Superseded();
        if (error instanceof RecordingsUnavailable) throw error;
        if (error instanceof RecordingFetchError) {
          if (error.status === 404) return 'gone';
          if (error.status === 401) {
            this.options.onSessionLost?.();
            this.fail(run, 'Your session has ended. Sign in again to play recordings.');
            throw new Finished();
          }
          // Asked wrongly: trying again would get the same answer.
          if (
            error.status >= 400 &&
            error.status < 500 &&
            error.status !== 408 &&
            error.status !== 429
          ) {
            throw error;
          }
        }
        if (attempt >= FETCH_ATTEMPTS) throw error;
        await pause(RETRY_WAIT_MS * 2 ** (attempt - 1), run.abort.signal);
      }
    }
  }

  /**
   * The box or the browser turned the run's sound down: the player plays on muted. A buffer that
   * has taken both tracks takes no picture-only init after them (Chrome refuses it), so a run that
   * has had sound starts again muted, in a fresh media source, at the playhead, as a player
   * without sound would; one that has not goes on, the file asked again for its picture alone.
   */
  private soundRefused(run: Run): 'read' {
    this.muted = true;
    this.options.onAudioFailed?.('unsupported');
    if (!run.sounded) return 'read';
    this.restartMuted(run);
    throw new Superseded();
  }

  /** The run that had sound starts again muted, in a fresh media source, where its picture stands. */
  private restartMuted(run: Run): void {
    // Before the first picture the playhead says nothing of the moment asked for: that moment.
    const at = this.pictureTimeMs ?? run.askedMs;
    void this.fullSeek(at);
  }

  /**
   * A both-tracks buffer plays only where both tracks are buffered. The picture is in past the
   * playhead and nothing there plays, for SOUNDLESS_MS: the recording's sound does not cover the
   * picture's moment, and the picture would stand still under a player that says it plays. The
   * picture is never lost over sound: the run plays on muted, and the sound is said unavailable.
   */
  private soundless(run: Run, now: number): boolean {
    const ranges = this.mse?.buffered;
    const at = this.options.video.currentTime;
    let playable = false;
    let end = Number.NEGATIVE_INFINITY;
    for (let index = 0; ranges && index < ranges.length; index += 1) {
      if (ranges.end(index) > at + SKIP_WITHIN_SECONDS) playable = true;
      end = Math.max(end, ranges.end(index));
    }
    // Sound that comes a little after its picture (a slow link, the newest stretch of a file
    // still being written) is not missing: only a picture well past the playhead counts, and
    // the wait starts over whenever more becomes playable.
    const pictureAhead =
      (run.keyframes.at(-1) ?? Number.NEGATIVE_INFINITY) - at >
      Math.max(CUSHION_SECONDS, 2 * run.pieceSeconds);
    const grew = end > run.soundlessEnd;
    run.soundlessEnd = end;
    if (
      this.sound === undefined ||
      !run.sounded ||
      this.userPaused ||
      playable ||
      !pictureAhead ||
      grew
    ) {
      run.soundlessSince = null;
      return false;
    }
    run.soundlessSince ??= now;
    if (now - run.soundlessSince < SOUNDLESS_MS) return false;
    this.options.onDiagnostic?.(
      `sound run stands still: picture buffered to ${String(run.keyframes.at(-1))} s, nothing playable at ${at.toFixed(3)} s; playing on muted`,
    );
    this.muted = true;
    this.options.onAudioFailed?.('unsupported');
    this.restartMuted(run);
    return true;
  }

  /**
   * The files of the run fetched with its sound, and how many of them came silent (none
   * recorded, expired, or not convertible: `Bullseye-Audio: silent`); null for a run without
   * sound. A file followed as it grows counts once. For the stats overlay.
   */
  get soundFiles(): { silent: number; fetched: number } | null {
    const run = this.run;
    if (run === null || this.sound === undefined) return null;
    let silent = 0;
    for (const quiet of run.soundFiles.values()) if (quiet) silent += 1;
    return { silent, fetched: run.soundFiles.size };
  }

  /** Starts reading the next file when what is in hand runs short. */
  private fill(run: Run): void {
    if (this.isOver(run) || run.loading || run.ended || run.queue.length > 0 || run.capped) return;
    if (Date.now() < run.idleUntil) return;
    if (run.targetS === null) {
      const ranges = this.mse?.buffered;
      const end = ranges && ranges.length > 0 ? ranges.end(ranges.length - 1) : 0;
      if (end - this.options.video.currentTime >= aheadSecondsAt(this.rate)) return;
    }
    run.loading = true;
    this.load(run).then(
      (result) => {
        run.loading = false;
        if (this.isOver(run)) return;
        if (result === 'capped') {
          this.pump(run);
          return;
        }
        if (result === 'read' || result === 'skipped') {
          run.polls = 0;
          run.idleUntil = 0;
        } else if (result === 'none') {
          run.polls += 1;
          run.idleUntil = Date.now() + FOLLOW_POLL_MS;
          if (run.polls >= FOLLOW_POLLS) this.finish(run);
        } else {
          // Footage that ended a moment ago (a segment that just closed): the next may still
          // come, and the listing that would name it may be empty for a while yet.
          if (run.fetchedThroughMs > Date.now() - 60_000 && run.polls < FOLLOW_POLLS) {
            run.polls += 1;
            run.idleUntil = Date.now() + FOLLOW_POLL_MS;
          } else {
            this.finish(run);
          }
        }
        this.pump(run);
        this.fill(run);
      },
      (error: unknown) => {
        run.loading = false;
        if (error instanceof Superseded || error instanceof Finished || isAbort(error)) return;
        if (this.isOver(run)) return;
        this.fail(run, error instanceof Error ? error.message : undefined);
      },
    );
  }

  /** Nothing more comes: the end, once the playhead gets there. */
  private finish(run: Run): void {
    run.ended = true;
    run.idleUntil = Number.POSITIVE_INFINITY;
    if (run.targetS !== null && run.queue.length === 0 && !run.appending) {
      // Not one picture was appended.
      if (run.timer !== null) clearInterval(run.timer);
      run.timer = null;
      run.said = 'nothing';
      this.options.onState('nothing');
      run.settle();
      return;
    }
    this.tick(run);
  }

  /**
   * Reads the next file, or what is new of the one being written, into pieces. Says what it
   * did: read bytes, skipped a file that was gone, found nothing new yet, or reached the end.
   */
  private async load(run: Run): Promise<'read' | 'skipped' | 'none' | 'end' | 'capped'> {
    const current = () => {
      if (this.isOver(run) || run.id !== this.runs) throw new Superseded();
    };
    let index = nextToFetch(run.placed, run.fetchedThroughMs);
    if (index === null) {
      run.placed = place(
        await this.options.segments(run.fetchedThroughMs, run.fetchedThroughMs + WINDOW_MS),
      );
      current();
      index = nextToFetch(run.placed, run.fetchedThroughMs);
      // A hole longer than one listing: ask where the footage goes on. Asked once more, from
      // there, when the footage named is not listed (an answer out of date); never a third time.
      for (
        let ask = 0, from = run.fetchedThroughMs;
        index === null && this.options.nextFootage && ask < 2;
        ask++
      ) {
        const next = await this.options.nextFootage(from);
        current();
        if (next === null || next <= from) break;
        run.placed = place(await this.options.segments(next, next + WINDOW_MS));
        current();
        index = nextToFetch(run.placed, run.fetchedThroughMs);
        from = next;
      }
      if (index === null) return 'end';
    }

    let item = run.placed[index];
    if (!item) return 'end';
    let had = run.files.get(item.startMs);
    if (had) {
      // Part of this file is in hand already: it was being written. The listing says whether
      // it grew or closed; the file itself is asked only for what the listing says is new.
      const fresh = place(await this.options.segments(item.startMs, item.startMs + WINDOW_MS));
      current();
      const row = fresh.find((candidate) => candidate.startMs === item?.startMs);
      run.placed = fresh;
      if (!row) {
        // Gone from the listing: removed.
        run.files.delete(item.startMs);
        this.removed(run, item);
        return 'skipped';
      }
      item = row;
      if (row.segment.sizeBytes <= (this.byAfter() ? had.listedBytes : had.bytes)) {
        if (row.segment.open) return 'none';
        run.files.delete(row.startMs);
        run.fetchedThroughMs = Math.max(run.fetchedThroughMs, row.endMs);
        return 'read';
      }
    }

    const asked = typeof performance === 'undefined' ? Date.now() : performance.now();
    const sound = this.sound;
    // A sound run's view has no Range: the rest of a growing file is the fragments after those
    // had. The plain view of a run without sound follows it by Range.
    const byAfter = this.byAfter();
    const url =
      sound === undefined
        ? this.options.url(item.segment)
        : this.options.url(item.segment, {
            tracks: 'all',
            audio: sound.audio,
            ...(byAfter && had ? { after: had.fragments } : {}),
          });
    let stream: ByteStream | 'gone';
    try {
      stream = await this.open(run, url, byAfter ? 0 : (had?.bytes ?? 0));
    } catch (error) {
      if (sound === undefined || !(error instanceof RecordingFetchError) || error.status !== 415) {
        throw error;
      }
      // The picture is never lost over sound: a box that cannot give this file's sound in the run's
      // format (one from before it served silence in its place) has the run play on muted. The
      // sound is said to be unavailable.
      return this.soundRefused(run);
    }
    current();
    if (stream !== 'gone' && sound !== undefined) {
      run.soundFiles.set(item.startMs, stream.silent === true);
    }
    if (stream !== 'gone') {
      const answered = typeof performance === 'undefined' ? Date.now() : performance.now();
      this.options.onFetched?.(item.startMs, Math.max(0, answered - asked));
    }
    if (stream === 'gone') {
      run.files.delete(item.startMs);
      this.removed(run, item);
      return 'skipped';
    }

    const splitter = new FragmentSplitter();
    had ??= { bytes: 0, timescale: null, listedBytes: 0, fragments: 0, tracks: [] };
    const file = had;
    file.listedBytes = item.segment.sizeBytes;
    let fragments = 0;
    let read = 0;
    let first = file.bytes === 0;
    for (;;) {
      const chunk = await stream.read();
      current();
      if (chunk === null) break;
      // A preview shows the first picture and no more: the rest of the file is not read (the
      // request ends with the run).
      if (this.previewing && run.targetS === null && run.queue.length === 0 && !run.appending) {
        run.capped = true;
        return 'capped';
      }
      read += chunk.length;
      for (const bytes of splitter.push(chunk)) {
        if (first) {
          first = false;
          const codec = codecOfInit(bytes);
          if (codec === null || !canPlay(codec, run.source)) {
            if (run.timer !== null) clearInterval(run.timer);
            run.timer = null;
            run.said = 'unsupported';
            this.options.onState('unsupported', codec ?? undefined);
            run.settle();
            throw new Finished();
          }
          if (sound !== undefined && !run.source.isTypeSupported(bothTracks(codec, sound.mime))) {
            // This browser plays the picture and the sound, but not the two in one buffer: the
            // run plays muted, and the sound is said to be unavailable. Nothing of this answer
            // is kept.
            run.soundFiles.delete(item.startMs);
            return this.soundRefused(run);
          }
          file.timescale = fileTimescale(bytes);
          if (sound !== undefined) {
            file.tracks = fileTracks(bytes);
            run.sounded = true;
          }
          run.queue.push({ bytes, item, init: true, startS: null, audio: false });
        } else {
          fragments += 1;
          // A both-tracks view has the audio in fragments of its own, timed in its own timescale.
          const track = sound === undefined ? null : fragmentTrack(bytes);
          const video = file.tracks[0]?.id;
          const audio = track !== null && video !== undefined && track !== video;
          const scale = audio
            ? file.tracks.find((each) => each.id === track)?.timescale
            : file.timescale;
          const start = fragmentStarts(bytes, scale ?? undefined)[0];
          const startS =
            start === undefined ? null : offsetSeconds(item.startMs, run.originMs) + start;
          run.queue.push({ bytes, item, init: false, startS, audio });
        }
        this.pump(run);
      }
      // Read no further ahead than the buffer will take soon: a long file of a high bitrate
      // would otherwise sit in memory whole. The network waits meanwhile.
      // (Two pieces at least: the player can tell where the first one ends only from the next.)
      while (
        run.queue.length > 1 &&
        bytesOf(run.queue.map((piece) => ({ bytes: piece.bytes.byteLength }))) >
          (this.options.limits?.inHandBytes ?? MAX_IN_HAND_BYTES)
      ) {
        await new Promise<void>((resolve) => {
          run.drained.push(resolve);
        });
        current();
      }
    }
    file.bytes += read;
    // The server's count where it says it (`after` counts its top-level fragments), else ours.
    file.fragments = stream.fragments ?? file.fragments + fragments;
    if (item.segment.open) {
      run.files.set(item.startMs, file);
      return read > 0 ? 'read' : 'none';
    }
    run.files.delete(item.startMs);
    run.fetchedThroughMs = Math.max(run.fetchedThroughMs + 1, item.endMs);
    return 'read';
  }

  private removed(run: Run, item: Placed): void {
    run.removed.push({ startMs: item.startMs, endMs: item.endMs });
    this.options.onNote?.({ kind: 'removed', fromMs: item.startMs, toMs: item.endMs });
    run.fetchedThroughMs = Math.max(run.fetchedThroughMs, item.endMs);
  }

  /** Puts the next piece in hand into the source buffer, when it is time for it. */
  private pump(run: Run): void {
    const mse = this.mse;
    if (this.isOver(run) || !mse || run.appending) return;
    const video = this.options.video;

    // Before playback starts: pieces wholly before the moment asked for are not needed.
    if (run.targetS !== null) {
      for (;;) {
        const piece = run.queue[0];
        // A piece ends where the next one of its track starts (the audio's of a both-tracks view
        // are among the picture's).
        const next = run.queue.find(
          (other, index) => index > 0 && (other.init || other.audio === piece?.audio),
        );
        if (!piece || piece.init || !next || next.init || next.startS === null) break;
        if (next.startS > run.targetS) break;
        run.queue.shift();
        this.release(run);
      }
    }

    const piece = run.queue[0];
    if (!piece) return;
    if (!piece.init && run.targetS !== null) {
      // The piece that holds the moment is known only once the next one of its own track starts
      // after it (or the file is read to its end). A sound run's audio piece behind a picture
      // says nothing of where that picture ends: taken for its next, the pictures before the
      // moment went in from the file's start, and the playhead stood at the moment asked for with
      // nothing there until the whole file before it had come.
      const next = run.queue.find(
        (other, index) => index > 0 && (other.init || other.audio === piece.audio),
      );
      const known = next !== undefined || !run.loading;
      if (!known) return;
    }
    const ranges = mse.buffered;
    const end = ranges && ranges.length > 0 ? ranges.end(ranges.length - 1) : null;
    if (!piece.init && run.targetS === null && end !== null) {
      const ahead = end - video.currentTime;
      if (ahead >= aheadSecondsAt(this.rate)) return;
      // Over the byte budget with something left to play: wait for the trim behind to make room.
      const held = bytesOf(run.inBuffer);
      if (held + piece.bytes.byteLength > this.budget() && ahead > MIN_AHEAD_SECONDS) return;
    }

    run.queue.shift();
    this.release(run);
    run.appending = true;
    if (piece.init) {
      const codec = codecOfInit(piece.bytes);
      // With sound, one SourceBuffer takes both tracks: its type names both codecs.
      const sound = this.sound;
      const mime =
        sound === undefined ? mimeType(codec ?? '') : bothTracks(codec ?? '', sound.mime);
      if (this.mime === null) {
        void mse.start(mime);
      } else if (this.mime !== mime) {
        // The camera's codec or its parameters changed between two files (decision D26).
        mse.changeType(mime);
      }
      this.mime = mime;
    }
    if (run.offsetFor !== piece.item.startMs) {
      mse.setTimestampOffset(offsetSeconds(piece.item.startMs, run.originMs));
      run.offsetFor = piece.item.startMs;
    }
    mse.append(piece.bytes);
    if (piece.startS !== null) {
      run.inBuffer.push({ startS: piece.startS, bytes: piece.bytes.byteLength });
    }
    // Only the picture's fragments start with a keyframe, where the buffer may be cut.
    if (piece.startS !== null && !piece.audio) {
      const last = run.keyframes.at(-1);
      if (last !== undefined && piece.startS > last) run.pieceSeconds = piece.startS - last;
      run.keyframes.push(piece.startS);
      run.keyframes.sort((a, b) => a - b);
    }
    void mse.whenIdle().then(() => {
      run.appending = false;
      if (this.isOver(run) || mse.failed) return;
      if (run.targetS !== null && piece.startS !== null && !piece.audio) this.start(run, piece);
      this.pump(run);
      this.fill(run);
    });
  }

  /** The piece that holds the moment asked for is in: show it, and play. */
  private start(run: Run, piece: Piece): void {
    const targetS = Math.max(run.targetS ?? 0, piece.startS ?? 0);
    run.targetS = null;
    const atMs = run.originMs + targetS * 1000;
    const video = this.options.video;
    // A paused video moved to where it already is does not seek: it says nothing more, and a
    // picture it has is the one to show (HAVE_CURRENT_DATA and not seeking).
    const stays = video.currentTime === targetS && video.readyState >= 2 && !video.seeking;
    video.currentTime = targetS;
    this.options.onTime(Math.max(run.askedMs, atMs));
    if (stays) this.releasePicture();
    else this.releasePictureAtFirstFrame(run);
    if (!this.userPaused && !this.held) this.play();
    this.say(run, this.userPaused ? 'paused' : 'playing', true);
    run.settle();
  }

  private tick(run: Run): void {
    if (this.run !== run || run.said === 'failed' || run.said === 'unsupported') return;
    const mse = this.mse;
    if (!mse) return;
    if (mse.failed) {
      this.fail(run, mse.failed);
      return;
    }
    this.fill(run);
    this.pump(run);
    const video = this.options.video;
    // Where the playhead is and since when it has stood still, for the stuck check below. Kept
    // up to date also while held or not started, so that the first tick after a long hold does
    // not find a playhead that "has not moved for minutes".
    const now = Date.now();
    if (
      !(Math.abs(video.currentTime - run.lastAt) <= 0.001) ||
      video.paused ||
      video.seeking ||
      this.held ||
      run.targetS !== null
    ) {
      run.lastAt = video.currentTime;
      run.movedAt = now;
    }
    // Held where there is no footage, or not started: nothing to report or move yet.
    if (this.held || run.targetS !== null) return;
    if (this.soundless(run, now)) return;
    const ranges = mse.buffered;
    let at = video.currentTime;
    this.options.onTime(run.originMs + at * 1000);
    if (!ranges || ranges.length === 0) return;

    // In a hole, or at the end of a stretch with more after it: jump to the next footage, and
    // say so when the hole is more than a moment and not a file already told as removed.
    let index = 0;
    while (index < ranges.length && ranges.end(index) <= at + SKIP_WITHIN_SECONDS) index += 1;
    // A playing video stops where the last buffered frame of its range begins. That frame lasts
    // as long as the camera was quiet after it (a stall that ends the file), seconds it may be:
    // far from the end of the range for the reach above. Stopped there for a moment, with a
    // picture and footage buffered later, the range is as good as ended.
    if (
      index < ranges.length &&
      ranges.start(index) <= at + 0.05 &&
      index + 1 < ranges.length &&
      ranges.end(index) - at <= LAST_FRAME_MAX_SECONDS &&
      now - run.movedAt >= STUCK_MS &&
      video.readyState < 3
    ) {
      this.options.onDiagnostic?.(
        `playback stuck on the last frame of a stretch; moving on: time ${at.toFixed(3)} s, readyState ${String(video.readyState)}, stretch ends ${ranges.end(index).toFixed(3)} s, next starts ${ranges.start(index + 1).toFixed(3)} s`,
      );
      index += 1;
    }
    if (index < ranges.length && ranges.start(index) > at + 0.05) {
      const to = ranges.start(index);
      if (index > 0 && to - ranges.end(index - 1) > NOTE_GAP_SECONDS) {
        const hole = {
          startMs: run.originMs + ranges.end(index - 1) * 1000,
          endMs: run.originMs + to * 1000,
        };
        const untold = subtract([hole], run.removed).reduce(
          (sum, span) => sum + span.endMs - span.startMs,
          0,
        );
        if (untold > NOTE_GAP_SECONDS * 1000) {
          this.options.onNote?.({ kind: 'skipped', fromMs: hole.startMs, toMs: hole.endMs });
          // The note may have replaced this player (low quality plays over the hole): the video
          // is the new player's now, and this one writes nothing more to it.
          if (this.run !== run) return;
        }
      }
      video.currentTime = to;
      at = to;
    }
    // Forget what lies well behind, up to a keyframe.
    // Over the byte budget (a stream of high bitrate), keep less behind: as little as
    // MIN_BEHIND_SECONDS, until what is held fits again.
    const first = ranges.start(0);
    const overBudget = bytesOf(run.inBuffer) > this.budget() * (1 - BUDGET_SLACK);
    const keepFrom = overBudget
      ? at - MIN_BEHIND_SECONDS
      : at - (this.options.limits?.keepBehindSeconds ?? KEEP_BEHIND_SECONDS);
    const cut = run.keyframes.filter((time) => time <= keepFrom).at(-1);
    const slack = overBudget ? 0 : TRIM_SLACK_SECONDS;
    if (cut !== undefined && cut - KEYFRAME_GUARD_SECONDS - first >= slack && cut > first) {
      run.keyframes = run.keyframes.filter((time) => time >= cut);
      run.inBuffer = run.inBuffer.filter((piece) => piece.startS >= cut);
      void mse.remove(first, cut - KEYFRAME_GUARD_SECONDS);
    }

    const bufferedEnd = ranges.end(ranges.length - 1);
    const atEnd = at >= bufferedEnd - AT_END_SECONDS;
    const inHand = run.queue.length > 0 || run.appending || run.loading;
    // At the end of what is buffered with more to come (the segment being written, or a slow
    // network): wait, paused, until a cushion has gathered, then play. Playing on at once would
    // stall again at every group of pictures.
    // At a faster rate the same time in real terms is more picture.
    const cushion = Math.max(CUSHION_SECONDS, 1.5 * run.pieceSeconds) * Math.max(1, this.rate);
    if (!run.cushion && atEnd && !run.ended && !this.userPaused) {
      run.cushion = true;
      video.pause();
    } else if (run.cushion && (bufferedEnd - at >= cushion || run.ended)) {
      run.cushion = false;
      if (!this.userPaused) this.play();
    }
    if (this.userPaused) this.say(run, 'paused');
    else if (run.cushion && run.polls > 0) this.say(run, 'caughtUp');
    else if (run.cushion) this.say(run, 'loading');
    else if (this.frameSlow) this.say(run, 'loading');
    else if (atEnd && run.ended && !inHand) this.say(run, 'ended');
    else if (atEnd && run.polls > 0) this.say(run, 'caughtUp');
    else if (atEnd && inHand) this.say(run, 'loading');
    else this.say(run, 'playing');
  }
}
