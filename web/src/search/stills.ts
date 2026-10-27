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

/** An answer, with the bytes of a 200 already read. */
interface Got {
  answer: StillAnswer;
  blob: Blob | null;
}

/** The one request for an address, shared by the slots that wait on it. */
interface Pending {
  controller: AbortController;
  users: number;
  promise: Promise<StillResult>;
}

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
  /** url -> the one request for it under way, and how many slots wait on it. */
  private readonly pending = new Map<string, Pending>();

  private readonly keep: number;

  /** `keep`: how many pictures are kept; `STILL_URLS_KEPT` but in tests. */
  constructor(options: { fetch: StillFetch; keep?: number }) {
    this.fetchStill = options.fetch;
    this.keep = options.keep ?? STILL_URLS_KEPT;
  }

  /** The picture already kept for `url`, if any, without asking. */
  peek(url: string): StillResult | null {
    const held = this.kept.get(url);
    if (!held) return null;
    this.kept.delete(url);
    this.kept.set(url, held);
    return { kind: 'picture', ...held };
  }

  /** Whether a picture is kept for `url`, without touching the order of the list. */
  has(url: string): boolean {
    return this.kept.has(url);
  }

  /**
   * The still at `url`. Slots that ask for the same address at once share one request: it is
   * aborted only when every one of them has let go.
   */
  load(url: string, signal: AbortSignal): Promise<StillResult> {
    const held = this.peek(url);
    if (held) return Promise.resolve(held);
    if (signal.aborted) return Promise.resolve(ABORTED);
    let shared = this.pending.get(url);
    if (!shared) {
      const controller = new AbortController();
      const entry: Pending = {
        controller,
        users: 0,
        promise: this.enqueue(url, controller.signal),
      };
      void entry.promise.then(() => {
        if (this.pending.get(url) === entry) this.pending.delete(url);
      });
      this.pending.set(url, entry);
      shared = entry;
    }
    const mine = shared;
    mine.users += 1;
    return new Promise((resolve) => {
      let settled = false;
      const onAbort = () => {
        if (settled) return;
        settled = true;
        mine.users -= 1;
        if (mine.users === 0) {
          mine.controller.abort();
          if (this.pending.get(url) === mine) this.pending.delete(url);
        }
        resolve(ABORTED);
      };
      signal.addEventListener('abort', onAbort, { once: true });
      void mine.promise.then((result) => {
        if (settled) return;
        settled = true;
        signal.removeEventListener('abort', onAbort);
        resolve(result);
      });
    });
  }

  private enqueue(url: string, signal: AbortSignal): Promise<StillResult> {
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
    const got = await this.fetchOnce(url, signal);
    if (got === 'aborted') return ABORTED;
    if (got === 'failed') return { kind: 'none', reason: 'failed' };
    if (got.answer.status === 429) {
      // Busy: once more after the wait the box asked for, then it is busy.
      const seconds = Number(got.answer.headers.get('Retry-After'));
      await waitFor(Number.isFinite(seconds) && seconds > 0 ? seconds * 1000 : 1000, signal);
      if (signal.aborted) return ABORTED;
      const again = await this.fetchOnce(url, signal);
      if (again === 'aborted') return ABORTED;
      if (again === 'failed' || again.answer.status === 429) {
        return { kind: 'none', reason: 'busy' };
      }
      return this.read(url, again);
    }
    return this.read(url, got);
  }

  /** One ask, the body of a 200 included, within `STILL_TIMEOUT_MS`. */
  private async fetchOnce(url: string, signal: AbortSignal): Promise<Got | 'aborted' | 'failed'> {
    if (signal.aborted) return 'aborted';
    const own = new AbortController();
    const abort = () => {
      own.abort();
    };
    signal.addEventListener('abort', abort);
    const timer = setTimeout(abort, STILL_TIMEOUT_MS);
    try {
      const answer = await this.fetchStill(url, own.signal);
      if (answer.status !== 200) return { answer, blob: null };
      // The body races the same limit: a box that answers and then stalls is a failure too.
      const body = answer.blob();
      const stalled = new Promise<never>((_, reject) => {
        if (own.signal.aborted) reject(new Error('timed out'));
        own.signal.addEventListener('abort', () => {
          reject(new Error('timed out'));
        });
      });
      return { answer, blob: await Promise.race([body, stalled]) };
    } catch {
      // Read again: the signal may have fired while the fetch was under way.
      return isAborted(signal) ? 'aborted' : 'failed';
    } finally {
      clearTimeout(timer);
      signal.removeEventListener('abort', abort);
    }
  }

  private read(url: string, { answer, blob }: Got): StillResult {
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
    if (blob === null) return { kind: 'none', reason: 'failed' };
    const at = Number(answer.headers.get(STILL_AT_HEADER));
    const keyframeAt =
      answer.headers.get(STILL_AT_HEADER) !== null && Number.isFinite(at) ? at : null;
    const picture = { url: URL.createObjectURL(blob), keyframeAt };
    // A picture that replaces one kept for the same address lets the old one go.
    const replaced = this.kept.get(url);
    if (replaced) {
      this.kept.delete(url);
      URL.revokeObjectURL(replaced.url);
    }
    this.kept.set(url, picture);
    while (this.kept.size > this.keep) {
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
