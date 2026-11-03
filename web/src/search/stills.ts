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
/**
 * The most pictures fetched ahead for results off the screen and not yet looked at: the rest of
 * the list loads after what is on screen, but never so far ahead that it pushes out of
 * `STILL_URLS_KEPT` what was just seen.
 */
export const STILLS_AHEAD = 100;
/** No answer in this long is a failure: above the box's encoder limit and its queue. */
export const STILL_TIMEOUT_MS = 8_000;
/**
 * A picture whose keyframe is further than this from the moment asked is of another moment: its
 * time chip's title and screen-reader words say how far (never a mark on the chip).
 */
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
  /** Asked while no slot waiting on it was on screen: counts against `STILLS_AHEAD`. */
  ahead?: boolean;
  /** For a caller that keeps the picture itself (`loadOwn`): on screen, and never kept here. */
  own?: boolean;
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
  /** How many of those slots are on (or near) the screen now. */
  near: number;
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
 * The still loader. At most `STILLS_IN_FLIGHT` are asked at once:
 * - first what is on screen, from the top of the screen down;
 * - then what is off it, from the top of the list down, up to `STILLS_AHEAD` not yet looked at.
 * Scrolling never cancels a request; it only changes its turn (`near`). A request is aborted when
 * its `signal` fires (its slot left the page). The pictures are kept as object addresses in a
 * least-recently-used list of `STILL_URLS_KEPT`, each let go (`URL.revokeObjectURL`) when evicted.
 */
export class StillLoader {
  private readonly fetchStill: StillFetch;
  private readonly queue: Waiting[] = [];
  private inFlight = 0;
  /** url -> picture, oldest first (a Map keeps its insertion order). */
  private readonly kept = new Map<string, { url: string; keyframeAt: number | null }>();
  /** url -> the one request for it under way, and how many slots wait on it. */
  private readonly pending = new Map<string, Pending>();
  /** url -> the slots waiting on it, each able to say it came on or left the screen. */
  private readonly slots = new Map<
    string,
    Set<{ place: Element | null; setNear: (near: boolean) => void }>
  >();
  /** Pictures fetched ahead that no slot on screen has shown yet. */
  private readonly unseen = new Set<string>();
  /** Requests under way for slots off the screen. */
  private ahead = 0;
  /** A pick is waiting for the slots of this task to say where they are. */
  private picking = false;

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
   * The still at `url`, asked for on screen (`near`) or ahead of it. Slots that ask for the same
   * address at once share one request: it is aborted only when every one of them has let go.
   */
  load(
    url: string,
    signal: AbortSignal,
    near = true,
    place: Element | null = null,
  ): Promise<StillResult> {
    const held = this.peek(url);
    if (held) {
      if (near) this.unseen.delete(url);
      return Promise.resolve(held);
    }
    if (signal.aborted) return Promise.resolve(ABORTED);
    const known = this.pending.get(url);
    const mine: Pending = known ?? {
      controller: new AbortController(),
      users: 0,
      near: 0,
      promise: Promise.resolve(ABORTED),
    };
    mine.users += 1;
    let isNear = near;
    if (isNear) mine.near += 1;
    const slots = this.slots.get(url) ?? new Set();
    const slot = {
      place,
      setNear: (now: boolean) => {
        if (now === isNear) return;
        isNear = now;
        mine.near += now ? 1 : -1;
      },
    };
    slots.add(slot);
    this.slots.set(url, slots);
    if (!known) {
      // Counted and placed before it is queued, so that its turn is right from the first.
      this.pending.set(url, mine);
      mine.promise = this.enqueue(url, mine.controller.signal);
      void mine.promise.then(() => {
        if (this.pending.get(url) === mine) this.pending.delete(url);
      });
    }
    const leave = () => {
      slots.delete(slot);
      if (slots.size === 0 && this.slots.get(url) === slots) this.slots.delete(url);
    };
    return new Promise((resolve) => {
      let settled = false;
      const onAbort = () => {
        if (settled) return;
        settled = true;
        leave();
        mine.users -= 1;
        if (isNear) mine.near -= 1;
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
        leave();
        signal.removeEventListener('abort', onAbort);
        resolve(result);
      });
    });
  }

  /**
   * The still at `url` for a caller that keeps its pictures itself (the keyframe walk of 32× and
   * above, `WalkPictures`): asked through the same queue, so within `STILLS_IN_FLIGHT`, as a picture
   * on screen; but never put among the pictures kept here, so it pushes none of them out. The
   * picture's address is the caller's to revoke.
   */
  loadOwn(url: string, signal: AbortSignal): Promise<StillResult> {
    if (signal.aborted) return Promise.resolve(ABORTED);
    return this.enqueue(url, signal, true);
  }

  /**
   * A slot waiting on `url` came on (or near) the screen, or left it: its request takes its new
   * turn, and is never cancelled for it. A picture already here that comes on screen is looked at.
   */
  near(url: string, on: boolean): void {
    for (const slot of this.slots.get(url) ?? []) slot.setNear(on);
    if (on) this.unseen.delete(url);
    this.soon();
  }

  /**
   * The slot showing `url` left the page (another search, another view): a picture fetched ahead
   * for it no longer counts against `STILLS_AHEAD`, so the next list's pictures are not held up.
   */
  release(url: string): void {
    if (this.unseen.delete(url)) this.soon();
  }

  private enqueue(url: string, signal: AbortSignal, own = false): Promise<StillResult> {
    return new Promise((resolve) => {
      const waiting: Waiting = { url, signal, resolve, ...(own ? { own } : {}) };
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
      this.soon();
    });
  }

  /**
   * The next request to ask, in reading order: one on screen, from the top of the screen down;
   * else one off it, from the top of the list down, while fewer than `STILLS_AHEAD` fetched ahead
   * are not yet looked at. The order is the slots' places on the page; a slot with no place goes
   * by when it was asked (the queue holds the newest first, so its end is the oldest).
   */
  private take(): Waiting | null {
    let best = -1;
    let bestNear = false;
    let bestPlace: Element | null = null;
    for (let at = this.queue.length - 1; at >= 0; at -= 1) {
      const waiting = this.queue[at];
      if (!waiting) continue;
      const near = waiting.own === true || (this.pending.get(waiting.url)?.near ?? 0) > 0;
      const place = this.placeOf(waiting.url);
      const first =
        best < 0 ||
        (near && !bestNear) ||
        (near === bestNear &&
          place !== null &&
          bestPlace !== null &&
          (place.compareDocumentPosition(bestPlace) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0);
      if (first) {
        best = at;
        bestNear = near;
        bestPlace = place;
      }
    }
    if (best < 0) return null;
    if (!bestNear && this.unseen.size + this.ahead >= STILLS_AHEAD) return null;
    const waiting = this.queue.splice(best, 1)[0] ?? null;
    if (waiting && !bestNear) waiting.ahead = true;
    return waiting;
  }

  /**
   * Picks once the slots asking now have all said whether they are on the screen: a page of
   * results asks for all its pictures at once, and the first three go to those on screen.
   */
  private soon() {
    if (this.picking) return;
    this.picking = true;
    setTimeout(() => {
      this.picking = false;
      this.next();
    }, 0);
  }

  /** Where on the page the first slot waiting on `url` is, if it said. */
  private placeOf(url: string): Element | null {
    for (const slot of this.slots.get(url) ?? []) if (slot.place?.isConnected) return slot.place;
    return null;
  }

  private next() {
    while (this.inFlight < STILLS_IN_FLIGHT) {
      const waiting = this.take();
      if (!waiting) return;
      this.inFlight += 1;
      if (waiting.ahead) this.ahead += 1;
      void this.ask(waiting).then((result) => {
        this.inFlight -= 1;
        if (waiting.ahead) this.ahead -= 1;
        // A picture fetched ahead that no slot on screen waits on is not looked at yet.
        if (
          result.kind === 'picture' &&
          waiting.own !== true &&
          (this.pending.get(waiting.url)?.near ?? 0) === 0 &&
          this.kept.has(waiting.url)
        ) {
          this.unseen.add(waiting.url);
        }
        waiting.resolve(result);
        this.next();
      });
    }
  }

  private async ask({ url, signal, own = false }: Waiting): Promise<StillResult> {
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
      return this.read(url, again, own);
    }
    return this.read(url, got, own);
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

  private read(url: string, { answer, blob }: Got, own = false): StillResult {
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
    // The caller keeps it (`loadOwn`): nothing kept here is pushed out for it.
    if (own) return { kind: 'picture', ...picture };
    // A picture that replaces one kept for the same address lets the old one go.
    const replaced = this.kept.get(url);
    if (replaced) {
      this.kept.delete(url);
      this.unseen.delete(url);
      URL.revokeObjectURL(replaced.url);
    }
    this.kept.set(url, picture);
    while (this.kept.size > this.keep) {
      const oldest = this.kept.keys().next();
      if (oldest.done) break;
      const gone = this.kept.get(oldest.value);
      this.kept.delete(oldest.value);
      this.unseen.delete(oldest.value);
      if (gone) URL.revokeObjectURL(gone.url);
    }
    return { kind: 'picture', ...picture };
  }
}

/** What a picture's time chip shows, and what its title and screen-reader words say. */
export interface StillTime {
  /** The picture's moment: its keyframe, or the moment asked when the box did not say. */
  atMs: number;
  /**
   * The time in the chip: the event's own for an event's picture, the
   * picture's moment for any other (a scrub position).
   */
  shownMs: number;
  /** How far the keyframe is from the moment asked, signed; null within `STILL_CAPTION_AFTER_MS`. */
  offMs: number | null;
  /**
   * "Picture from 3:05:10 PM", and how far from the event when it is of another moment:
   * ", 5 sec before the event" (from the event's start when it is known).
   */
  sentence: string;
}

/**
 * The time chip of a picture, or null when there is no picture. `eventMs` is the start of the
 * event the picture is of: the chip shows it, and an off picture says how far from it it is.
 */
export function stillTimeOf(
  result: StillResult | null,
  askedMs: number,
  words: (ms: number) => string,
  eventMs?: number,
): StillTime | null {
  if (result?.kind !== 'picture') return null;
  const atMs = result.keyframeAt ?? askedMs;
  const shownMs = eventMs ?? atMs;
  const off = atMs - askedMs;
  const offMs = Math.abs(off) > STILL_CAPTION_AFTER_MS ? off : null;
  const from = `Picture from ${words(atMs)}`;
  if (offMs === null) return { atMs, shownMs, offMs, sentence: from };
  const away = atMs - (eventMs ?? askedMs);
  const seconds = Math.round(Math.abs(away) / 1000);
  const how =
    seconds === 0
      ? 'at the start of the event'
      : `${String(seconds)} sec ${away > 0 ? 'after' : 'before'} the event`;
  return { atMs, shownMs, offMs, sentence: `${from}, ${how}` };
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
