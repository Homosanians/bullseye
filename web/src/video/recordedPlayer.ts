/*
 * Plays recordings from a moment on (decision D8): the server's segment files as they are,
 * each placed on the player's timeline by its start time, through the same MsePlayer the live
 * tiles use.
 *
 * One seek is one "run". It takes the segment that holds the moment as the origin of a new
 * media source's timeline, so the player's time is wall-clock time minus that origin across
 * files and across holes. It then keeps one file ahead of the playhead, removes what lies far
 * behind it (up to a keyframe), and skips a hole in the footage with a note, never silently.
 * A newer seek ends the run before it: its requests are aborted and what they bring is dropped.
 *
 * The rules, in seconds of video:
 * - The next file is fetched when less than AHEAD_SECONDS are buffered ahead, one at a time,
 *   and only after the one before is in the buffer: the buffer holds at most about the file
 *   being played, the next one and KEEP_BEHIND_SECONDS behind the playhead.
 * - Behind the playhead KEEP_BEHIND_SECONDS are kept; older video is removed in steps of at
 *   least TRIM_SLACK_SECONDS, up to just before the start of a fragment, which in a recorded
 *   file always starts with a keyframe.
 * - A seek to a moment already buffered only moves the playhead.
 * - Within SKIP_WITHIN_SECONDS of the end of a buffered stretch that is not the last, the
 *   playhead jumps to the next one. A jump over more than NOTE_GAP_SECONDS is told (`onNote`).
 * - A file the server no longer has (404: retention removed it after the list was read) is a
 *   hole, told like one. 401 ends playback and says the session is gone. Other failures are
 *   tried FETCH_ATTEMPTS times with growing waits, then playback fails and says why.
 * - Caught up with the segment still being written, the player asks for the rest of that file
 *   every FOLLOW_POLL_MS, FOLLOW_POLLS times without anything new before it calls it the end.
 */
import type { RecordedSegment } from '../api/types';
import { canPlay, mediaSourceClass, mimeType } from './codecs';
import { fileTimescale, fragmentStarts } from './fragment';
import { MsePlayer, type MediaSourceClass, type VideoLike } from './mse';
import {
  codecOfInit,
  nextToFetch,
  offsetSeconds,
  place,
  startAt,
  type Placed,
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
}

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
}

export type FetchBytes = (url: string, init: FetchBytesInit) => Promise<ArrayBuffer>;

export interface RecordedPlayerOptions {
  video: RecordedVideo;
  /** The browser's media source class; the default is the browser's own. */
  mediaSource?: MediaSourceClass | null;
  /** The segments that overlap a range, from the API. */
  segments: (fromMs: number, toMs: number) => Promise<RecordedSegment[]>;
  /** Where the next footage at or after a moment starts, for a hole longer than a listing; null when there is none. */
  nextFootage?: (afterMs: number) => Promise<number | null>;
  url: (segment: RecordedSegment) => string;
  fetchBytes?: FetchBytes;
  onState: (state: PlaybackState, detail?: string) => void;
  /** The wall-clock time of the picture on screen, a few times a second while there is one. */
  onTime: (timeMs: number) => void;
  onNote?: (note: PlaybackNote) => void;
  /** The server answered 401: the session ended. */
  onSessionLost?: () => void;
}

/** How much footage is listed at a time, from the moment asked for on. */
export const WINDOW_MS = 10 * 60_000;
export const AHEAD_SECONDS = 20;
export const KEEP_BEHIND_SECONDS = 30;
export const TRIM_SLACK_SECONDS = 10;
export const SKIP_WITHIN_SECONDS = 0.15;
export const NOTE_GAP_SECONDS = 1;
export const TICK_MS = 250;
export const FETCH_ATTEMPTS = 3;
/** The wait before the second attempt; it doubles for each one after. */
export const RETRY_WAIT_MS = 1000;
export const FOLLOW_POLL_MS = 2000;
export const FOLLOW_POLLS = 15;
/** A removal ends this far before a keyframe, so that rounding never takes the keyframe with it. */
const KEYFRAME_GUARD_SECONDS = 0.001;
/** The playhead this close to the end of what is buffered is at the end. */
const AT_END_SECONDS = 0.3;

/** The browser's fetch, with a range for the rest of a growing file. */
export async function fetchWhole(url: string, init: FetchBytesInit): Promise<ArrayBuffer> {
  const from = init.from ?? 0;
  const response = await fetch(url, {
    signal: init.signal,
    headers: { Accept: 'video/mp4', ...(from > 0 ? { Range: `bytes=${from}-` } : {}) },
  });
  // Asked from the end of the file: nothing new yet.
  if (response.status === 416) return new ArrayBuffer(0);
  if (!response.ok) throw new RecordingFetchError(response.status);
  const bytes = await response.arrayBuffer();
  // A server that ignores the range sends the whole file again.
  return from > 0 && response.status === 200 ? bytes.slice(from) : bytes;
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

interface Run {
  id: number;
  abort: AbortController;
  originMs: number;
  placed: Placed[];
  /** Everything up to here, wall-clock time, is in the buffer or was skipped. */
  fetchedThroughMs: number;
  /** Bytes already appended of files that were still growing, and their timescale, by start. */
  partial: Map<number, { bytes: number; timescale: number | null }>;
  /** Where fragments start, in seconds of the player's timeline: places a removal may end. */
  keyframes: number[];
  busy: boolean;
  /** No fetch before this time (Date.now()), while following the segment being written. */
  idleUntil: number;
  polls: number;
  ended: boolean;
  timer: ReturnType<typeof setInterval> | null;
  said: PlaybackState | null;
  source: MediaSourceClass;
  /** Where the first file appended starts: later than the origin when files before it were gone. */
  firstMs: number | null;
}

export class RecordedPlayer {
  private mse: MsePlayer | null = null;
  private mime: string | null = null;
  private runs = 0;
  private run: Run | null = null;
  private userPaused = false;
  /** Held by `hold`: paused, but not by the viewer. */
  private held = false;
  private suspended: { timeMs: number } | null = null;

  constructor(private readonly options: RecordedPlayerOptions) {}

  /** The wall-clock time on screen, or null when nothing plays. */
  get timeMs(): number | null {
    return this.run === null ? null : this.run.originMs + this.options.video.currentTime * 1000;
  }

  /** Plays from `timeMs`: at once when it is buffered, otherwise after fetching its file. */
  async seek(timeMs: number): Promise<void> {
    this.suspended = null;
    this.held = false;
    const run = this.run;
    // Only a run that is still going: after a failure its timer is gone, and a new run starts.
    if (run && run.timer !== null && this.mse && !this.mse.failed && this.inBuffer(run, timeMs)) {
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
    if (this.suspended) {
      void this.seek(this.suspended.timeMs);
      return;
    }
    if (!this.run) return;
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
    this.end();
  }

  private end(): void {
    this.runs += 1;
    if (this.run) {
      this.run.abort.abort();
      if (this.run.timer !== null) clearInterval(this.run.timer);
    }
    this.run = null;
    this.options.video.removeEventListener('waiting', this.onWaiting);
    this.mse?.stop();
    this.mse = null;
    this.mime = null;
  }

  private play(): void {
    this.options.video.play().catch(() => undefined);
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
    this.end();
    const id = this.runs;
    const { onState } = this.options;
    const Source =
      this.options.mediaSource === undefined ? mediaSourceClass() : this.options.mediaSource;
    if (Source === null) {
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
      if (begin === null && this.options.nextFootage) {
        const next = await this.options.nextFootage(timeMs);
        current();
        if (next !== null && next >= timeMs) {
          placed = place(await this.options.segments(next, next + WINDOW_MS));
          current();
          begin = startAt(placed, next);
        }
      }
      if (begin === null) {
        onState('nothing');
        return;
      }
      if (begin.atMs > timeMs + 1000) {
        this.options.onNote?.({ kind: 'later', askedMs: timeMs, atMs: begin.atMs });
      }

      const originMs = placed[begin.index]?.startMs ?? begin.atMs;
      const run: Run = {
        id,
        abort,
        originMs,
        placed,
        fetchedThroughMs: originMs,
        partial: new Map(),
        keyframes: [],
        busy: true,
        idleUntil: 0,
        polls: 0,
        ended: false,
        timer: null,
        said: 'loading',
        source: Source,
        firstMs: null,
      };
      this.run = run;
      this.mse = new MsePlayer(this.options.video, Source, {
        onFailed: (reason) => {
          if (this.run === run) this.fail(run, reason);
        },
      });
      this.options.video.addEventListener('waiting', this.onWaiting);

      // The first file: where the moment is. A file that is gone is skipped to the next.
      let first = await this.fetchNext(run, Source);
      while (first === 'skipped') first = await this.fetchNext(run, Source);
      current();
      if (first !== 'appended') {
        onState('nothing');
        return;
      }
      const atMs = Math.max(begin.atMs, run.firstMs ?? originMs);
      this.options.video.currentTime = (atMs - originMs) / 1000;
      this.options.onTime(atMs);
      if (!this.userPaused) this.play();
      run.busy = false;
      this.say(run, this.userPaused ? 'paused' : 'playing', true);
      run.timer = setInterval(() => {
        this.tick(run);
      }, TICK_MS);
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
    run.said = 'failed';
    this.options.onState('failed', detail);
  }

  private readonly onWaiting = (): void => {
    if (this.run) this.tick(this.run);
  };

  /** Fetches a file, or the rest of one, trying again on failures that may pass. */
  private async fetchFile(run: Run, url: string, from: number): Promise<ArrayBuffer | 'gone'> {
    const fetchBytes = this.options.fetchBytes ?? fetchWhole;
    for (let attempt = 1; ; attempt++) {
      try {
        return await fetchBytes(url, {
          signal: run.abort.signal,
          from: from > 0 ? from : undefined,
        });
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
   * Puts the next file (or what is new of the one being written) in the buffer. Says what it
   * did: appended bytes, skipped a file that was gone, found nothing new yet, or reached the end.
   */
  private async fetchNext(
    run: Run,
    Source: MediaSourceClass,
  ): Promise<'appended' | 'skipped' | 'none' | 'end'> {
    const current = () => {
      if (this.run !== run || run.id !== this.runs) throw new Superseded();
    };
    let index = nextToFetch(run.placed, run.fetchedThroughMs);
    if (index === null) {
      run.placed = place(
        await this.options.segments(run.fetchedThroughMs, run.fetchedThroughMs + WINDOW_MS),
      );
      current();
      index = nextToFetch(run.placed, run.fetchedThroughMs);
      if (index === null && this.options.nextFootage) {
        // A hole longer than one listing: ask where the footage goes on.
        const next = await this.options.nextFootage(run.fetchedThroughMs);
        current();
        if (next !== null && next > run.fetchedThroughMs) {
          run.placed = place(await this.options.segments(next, next + WINDOW_MS));
          current();
          index = nextToFetch(run.placed, run.fetchedThroughMs);
        }
      }
      if (index === null) return 'end';
    }

    const item = run.placed[index];
    if (!item) return 'end';
    const have = run.partial.get(item.startMs);
    const bytes = await this.fetchFile(run, this.options.url(item.segment), have?.bytes ?? 0);
    current();
    const mse = this.mse;
    if (!mse) throw new Superseded();

    if (bytes === 'gone') {
      this.options.onNote?.({ kind: 'removed', fromMs: item.startMs, toMs: item.endMs });
      run.partial.delete(item.startMs);
      run.fetchedThroughMs = Math.max(run.fetchedThroughMs, item.endMs);
      return 'skipped';
    }

    if (bytes.byteLength === 0) {
      // Nothing new in the file being written. Once it is closed, what was fetched is all of it.
      if (!item.segment.open) {
        run.fetchedThroughMs = Math.max(run.fetchedThroughMs, item.endMs);
        run.partial.delete(item.startMs);
        return 'appended';
      }
      return 'none';
    }

    let timescale = have?.timescale ?? null;
    if (!have) {
      const codec = codecOfInit(bytes);
      if (codec === null || !canPlay(codec, Source)) {
        if (run.timer !== null) clearInterval(run.timer);
        run.timer = null;
        run.said = 'unsupported';
        this.options.onState('unsupported', codec ?? undefined);
        throw new Finished();
      }
      const mime = mimeType(codec);
      if (this.mime === null) {
        void mse.start(mime);
      } else if (this.mime !== mime) {
        // The camera's codec or its parameters changed between two files (decision D26).
        mse.changeType(mime);
      }
      this.mime = mime;
      timescale = fileTimescale(bytes);
    }

    const offset = offsetSeconds(item.startMs, run.originMs);
    mse.setTimestampOffset(offset);
    mse.append(bytes);
    for (const start of fragmentStarts(bytes, timescale ?? undefined)) {
      run.keyframes.push(offset + start);
    }
    run.keyframes.sort((a, b) => a - b);
    run.firstMs ??= item.startMs;
    await mse.whenIdle();
    current();
    if (mse.failed) throw new Finished();

    if (item.segment.open) {
      // It grows: the next fetch asks for what comes after these bytes.
      run.partial.set(item.startMs, { bytes: (have?.bytes ?? 0) + bytes.byteLength, timescale });
    } else {
      run.partial.delete(item.startMs);
      run.fetchedThroughMs = Math.max(run.fetchedThroughMs + 1, item.endMs);
    }
    return 'appended';
  }

  private tick(run: Run): void {
    if (this.run !== run || run.said === 'failed' || run.said === 'unsupported') return;
    const mse = this.mse;
    if (!mse) return;
    if (mse.failed) {
      this.fail(run, mse.failed);
      return;
    }
    // Held where there is no footage: the screen shows the moment picked, not this picture's.
    if (this.held) return;
    const video = this.options.video;
    const ranges = mse.buffered;
    let at = video.currentTime;
    this.options.onTime(run.originMs + at * 1000);
    if (!ranges || ranges.length === 0) return;

    // In a hole, or at the end of a stretch with more after it: jump to the next footage, and
    // say so when the hole is more than a moment.
    let index = 0;
    while (index < ranges.length && ranges.end(index) <= at + SKIP_WITHIN_SECONDS) index += 1;
    if (index < ranges.length && ranges.start(index) > at + 0.05) {
      const to = ranges.start(index);
      if (index > 0 && to - ranges.end(index - 1) > NOTE_GAP_SECONDS) {
        this.options.onNote?.({
          kind: 'skipped',
          fromMs: run.originMs + ranges.end(index - 1) * 1000,
          toMs: run.originMs + to * 1000,
        });
      }
      video.currentTime = to;
      at = to;
    }
    // Forget what lies well behind, up to a keyframe.
    const keepFrom = at - KEEP_BEHIND_SECONDS;
    const first = ranges.start(0);
    const cut = run.keyframes.filter((time) => time <= keepFrom).at(-1);
    if (cut !== undefined && cut - KEYFRAME_GUARD_SECONDS - first >= TRIM_SLACK_SECONDS) {
      run.keyframes = run.keyframes.filter((time) => time >= cut);
      void mse.remove(first, cut - KEYFRAME_GUARD_SECONDS);
    }

    const bufferedEnd = ranges.end(ranges.length - 1);
    const atEnd = at >= bufferedEnd - AT_END_SECONDS;
    if (run.ended && atEnd) {
      this.say(run, this.userPaused ? 'paused' : 'ended');
      return;
    }

    if (!run.busy && bufferedEnd - at < AHEAD_SECONDS && Date.now() >= run.idleUntil) {
      run.busy = true;
      this.fetchNext(run, run.source).then(
        (result) => {
          run.busy = false;
          if (this.run !== run) return;
          if (result === 'appended' || result === 'skipped') {
            run.polls = 0;
            run.idleUntil = 0;
            this.tick(run);
            return;
          }
          const last = run.placed.at(-1);
          // The segment being written, or one that closed a moment ago: more may come.
          const recent =
            last !== undefined && (last.segment.open || last.endMs > Date.now() - 60_000);
          if (result === 'none' || recent) {
            run.polls += 1;
            run.idleUntil = Date.now() + FOLLOW_POLL_MS;
            if (run.polls < FOLLOW_POLLS) return;
          }
          // Nothing more comes: the end, once the playhead gets there.
          run.ended = true;
          run.idleUntil = Number.POSITIVE_INFINITY;
          this.tick(run);
        },
        (error: unknown) => {
          run.busy = false;
          if (error instanceof Superseded || error instanceof Finished || isAbort(error)) return;
          this.fail(run, error instanceof Error ? error.message : undefined);
        },
      );
    }

    if (this.userPaused) this.say(run, 'paused');
    else if (atEnd && run.polls > 0) this.say(run, 'caughtUp');
    else if (atEnd && run.busy) this.say(run, 'loading');
    else this.say(run, 'playing');
  }
}
