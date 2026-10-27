import { createContext, useContext } from 'react';

/*
 * The box's JPEG stills of recorded moments: which moment an event's picture is of, and one
 * loader that asks for them, bounded in flight, in time and in memory. Search's results, the
 * timeline's event previews and its picture strip all go through here; the server's push
 * notifications use the same moment (`StillMoment` in Bullseye.Control.Domain), checked against
 * the same table (`stillMoment.vectors.json`). The browser decodes no video for a still.
 */

/** An event's still is asked this long after its start, so that it shows what the event is about. */
export const STILL_AFTER_START_MS = 2_000;
/** The most stills asked for at once: the box makes at most this many for one session. */
export const STILLS_IN_FLIGHT = 3;
/** The pictures kept as object addresses; the oldest is let go past this. */
export const STILL_URLS_KEPT = 200;
/** No answer in this long is a failure: above the box's encoder limit and its queue. */
export const STILL_TIMEOUT_MS = 8_000;
/** A picture whose keyframe is further than this from the moment asked says when it is from. */
export const STILL_CAPTION_AFTER_MS = 1_000;
/** The header that says which keyframe a still is of (Unix milliseconds). */
export const STILL_AT_HEADER = 'X-Bullseye-Still-At';

export type StillResult =
  | { kind: 'picture'; url: string; keyframeAt: number | null }
  | { kind: 'none'; reason: 'no-recording' | 'not-yet' | 'busy' | 'failed' | 'aborted' };

/**
 * The one "best picture" rule of an event, until Phase 1d's best frame replaces it here: 2 s
 * after the start, so the picture shows what the event is about rather than the instant it
 * began; the middle of an event shorter than 4 s; never past its end. An open event uses the
 * start plus 2 s. Times are Unix milliseconds.
 */
export function stillMomentOf(event: { start: string; end: string | null }): number {
  return stillMomentOfMs(
    Date.parse(event.start),
    event.end === null ? null : Date.parse(event.end),
  );
}

/** `stillMomentOf` in milliseconds. */
export function stillMomentOfMs(startMs: number, endMs: number | null): number {
  if (endMs === null) return startMs + STILL_AFTER_START_MS;
  const length = Math.max(0, endMs - startMs);
  if (length < 2 * STILL_AFTER_START_MS) return startMs + Math.floor(length / 2);
  return startMs + STILL_AFTER_START_MS;
}

/** What a still fetch answers: the browser's `Response` is one. */
export interface StillAnswer {
  status: number;
  headers: { get(name: string): string | null };
  blob(): Promise<Blob>;
}

/** Asks for one still. The browser's `fetch` in the app; a stand-in in the mock and in tests. */
export type StillFetch = (url: string, signal: AbortSignal) => Promise<StillAnswer>;

/** The browser's fetch, with the session's cookie (same origin) and asking for a JPEG. */
export const browserStillFetch: StillFetch = (url, signal) =>
  fetch(url, { signal, credentials: 'same-origin', headers: { Accept: 'image/jpeg' } });

interface Waiting {
  url: string;
  signal: AbortSignal;
  resolve: (result: StillResult) => void;
}

const ABORTED: StillResult = { kind: 'none', reason: 'aborted' };

const isAborted = (signal: AbortSignal) => signal.aborted;

function waitFor(ms: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    const timer = setTimeout(done, ms);
    function done() {
      clearTimeout(timer);
      signal.removeEventListener('abort', done);
      resolve();
    }
    signal.addEventListener('abort', done);
  });
}

/**
 * The still loader: requests are queued newest first (what was just scrolled to comes before
 * what scrolled past), at most `STILLS_IN_FLIGHT` are asked at once, each is aborted when its
 * `signal` fires, and the pictures are kept as object addresses in a least-recently-used list of
 * `STILL_URLS_KEPT`, each one let go (`URL.revokeObjectURL`) when it is evicted.
 */
export class StillLoader {
  private readonly fetchStill: StillFetch;
  private readonly queue: Waiting[] = [];
  private inFlight = 0;
  /** url -> picture, oldest first (a Map keeps its insertion order). */
  private readonly kept = new Map<string, { url: string; keyframeAt: number | null }>();

  constructor(options: { fetch: StillFetch }) {
    this.fetchStill = options.fetch;
  }

  /** The picture already kept for `url`, if any, without asking. */
  peek(url: string): StillResult | null {
    const held = this.kept.get(url);
    if (!held) return null;
    this.kept.delete(url);
    this.kept.set(url, held);
    return { kind: 'picture', ...held };
  }

  load(url: string, signal: AbortSignal): Promise<StillResult> {
    const held = this.peek(url);
    if (held) return Promise.resolve(held);
    if (signal.aborted) return Promise.resolve(ABORTED);
    return new Promise((resolve) => {
      const waiting: Waiting = { url, signal, resolve };
      // Newest first: the result just scrolled to is asked before those that came before it.
      this.queue.unshift(waiting);
      signal.addEventListener(
        'abort',
        () => {
          const at = this.queue.indexOf(waiting);
          if (at >= 0) {
            this.queue.splice(at, 1);
            resolve(ABORTED);
          }
        },
        { once: true },
      );
      this.next();
    });
  }

  private next() {
    while (this.inFlight < STILLS_IN_FLIGHT) {
      const waiting = this.queue.shift();
      if (!waiting) return;
      this.inFlight += 1;
      void this.ask(waiting).then((result) => {
        this.inFlight -= 1;
        waiting.resolve(result);
        this.next();
      });
    }
  }

  private async ask({ url, signal }: Waiting): Promise<StillResult> {
    const answer = await this.fetchOnce(url, signal);
    if (answer === 'aborted') return ABORTED;
    if (answer === 'failed') return { kind: 'none', reason: 'failed' };
    if (answer.status === 429) {
      // Busy: once more after the wait the box asked for, then it is busy.
      const seconds = Number(answer.headers.get('Retry-After'));
      await waitFor(Number.isFinite(seconds) && seconds > 0 ? seconds * 1000 : 1000, signal);
      if (signal.aborted) return ABORTED;
      const again = await this.fetchOnce(url, signal);
      if (again === 'aborted') return ABORTED;
      if (again === 'failed' || again.status === 429) return { kind: 'none', reason: 'busy' };
      return this.read(url, again, signal);
    }
    return this.read(url, answer, signal);
  }

  private async fetchOnce(
    url: string,
    signal: AbortSignal,
  ): Promise<StillAnswer | 'aborted' | 'failed'> {
    if (signal.aborted) return 'aborted';
    const own = new AbortController();
    const abort = () => {
      own.abort();
    };
    signal.addEventListener('abort', abort);
    const timer = setTimeout(abort, STILL_TIMEOUT_MS);
    try {
      return await this.fetchStill(url, own.signal);
    } catch {
      // Read again: the signal may have fired while the fetch was under way.
      return isAborted(signal) ? 'aborted' : 'failed';
    } finally {
      clearTimeout(timer);
      signal.removeEventListener('abort', abort);
    }
  }

  private async read(url: string, answer: StillAnswer, signal: AbortSignal): Promise<StillResult> {
    switch (answer.status) {
      case 200:
        break;
      case 404:
        return { kind: 'none', reason: 'no-recording' };
      case 409:
        return { kind: 'none', reason: 'not-yet' };
      default:
        // 422 too large, 503 could not be made, or anything else.
        return { kind: 'none', reason: 'failed' };
    }
    let blob: Blob;
    try {
      blob = await answer.blob();
    } catch {
      return signal.aborted ? ABORTED : { kind: 'none', reason: 'failed' };
    }
    const at = Number(answer.headers.get(STILL_AT_HEADER));
    const keyframeAt =
      answer.headers.get(STILL_AT_HEADER) !== null && Number.isFinite(at) ? at : null;
    const picture = { url: URL.createObjectURL(blob), keyframeAt };
    this.kept.set(url, picture);
    while (this.kept.size > STILL_URLS_KEPT) {
      const oldest = this.kept.keys().next();
      if (oldest.done) break;
      const gone = this.kept.get(oldest.value);
      this.kept.delete(oldest.value);
      if (gone) URL.revokeObjectURL(gone.url);
    }
    return { kind: 'picture', ...picture };
  }
}

/** The caption of a picture from another moment than the one asked: "Picture from 3:05:10 PM", or null. */
export function captionOf(
  result: StillResult | null,
  askedMs: number,
  words: (ms: number) => string,
): string | null {
  if (result?.kind !== 'picture' || result.keyframeAt === null) return null;
  return Math.abs(result.keyframeAt - askedMs) > STILL_CAPTION_AFTER_MS
    ? `Picture from ${words(result.keyframeAt)}`
    : null;
}

let shared: StillLoader | null = null;

/** The app's one loader, so that the bound in flight holds across every screen. */
export const StillLoaderContext = createContext<StillLoader | null>(null);

/** The loader provided above, or the app's own on the browser's fetch. */
export function useStillLoader(): StillLoader {
  const provided = useContext(StillLoaderContext);
  if (provided) return provided;
  shared ??= new StillLoader({ fetch: browserStillFetch });
  return shared;
}
