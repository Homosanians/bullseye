import { createContext, useContext } from 'react';
import type { StreamRole } from '../api/types';
import { KeyframeDecoders, type DecodedPicture } from './keyframeDecoder';
import { KEYFRAME_MAX_MOMENTS, parseKeyframeAnswer, type KeyframeConfig } from './keyframeWire';

/*
 * Trick play's pictures (the box sends raw keyframes and the
 * browser decodes them): the drag preview of the grid (`gridScrub.ts`) and the keyframe walk of
 * 32× to 128× (`keyframeWalk.ts`) ask here for a camera's picture at a moment. The box answers
 * with the recording's own keyframes (`keyframeWire.ts`), and this browser decodes them
 * (`keyframeDecoder.ts`). No picture is made on the box, so a drag and a fast walk keep up.
 *
 * - The keyframes are kept as the box sent them (encoded, a few tens of kilobytes each, at most
 *   `KEEP_BYTES`), each with the span it is the picture of (up to the next keyframe), so a moment
 *   within a span already here costs no request; a picture is decoded when it is asked for.
 * - The moments asked for one camera in the same turn go in one request (at most
 *   `KEYFRAME_MAX_MOMENTS`), with those ahead in the drag's or the walk's direction; at most
 *   `IN_FLIGHT` requests are under way (the box's limit for a session).
 * - A camera whose codec this browser cannot decode (H.265 in some browsers), a box without the
 *   route, or keyframes that fail to decode `DECODE_FAILURES` times in a row, is `unsupported`:
 *   its tiles use the stills, as before. A busy or restarting box is only asked again.
 */

/** The most encoded keyframes kept, in bytes. */
export const KEEP_BYTES = 16 * 1024 * 1024;
/** The requests under way at once (the box's `KeyframeRelayLimit.PerSession`). */
export const IN_FLIGHT = 2;
/** The decodes in a row that may fail before a camera goes back to its stills. */
export const DECODE_FAILURES = 3;
/** A camera's keyframes are taken to be this far apart until some have come. */
export const DEFAULT_SPACING_MS = 2000;

export type KeyframeResult =
  | { kind: 'picture'; picture: DecodedPicture; keyframeAt: number; nextAt: number }
  | {
      kind: 'none';
      reason: 'no-recording' | 'not-yet' | 'busy' | 'failed' | 'aborted' | 'unsupported';
    };

/** What a keyframe request answers: the browser's `Response` is one. */
export interface KeyframeAnswer {
  status: number;
  arrayBuffer(): Promise<ArrayBuffer>;
}

export type KeyframeFetch = (url: string, signal: AbortSignal) => Promise<KeyframeAnswer>;

/** The decoder pool as the source uses it. */
export interface KeyframePictures {
  supported(config: KeyframeConfig): Promise<boolean>;
  decode(
    config: KeyframeConfig,
    sample: Uint8Array,
  ): Promise<{ image: CanvasImageSource & { close?: () => void }; width: number; height: number }>;
  close(): void;
}

export interface KeyframeSourceOptions {
  fetch: KeyframeFetch;
  /** The address of a request for some moments of a camera's stream. */
  address: (deviceId: string, moments: readonly number[], stream: StreamRole) => string;
  pictures: KeyframePictures;
  keepBytes?: number;
}

interface Held {
  keyframeMs: number;
  nextMs: number;
  config: KeyframeConfig;
  sample: Uint8Array;
  used: number;
}

interface Waiter {
  atMs: number;
  signal: AbortSignal;
  resolve: (result: KeyframeResult) => void;
}

interface Batch {
  deviceId: string;
  stream: StreamRole;
  waiters: Waiter[];
  /** Moments fetched ahead, for no one yet. */
  ahead: Set<number>;
}

const ABORTED: KeyframeResult = { kind: 'none', reason: 'aborted' };
const UNSUPPORTED: KeyframeResult = { kind: 'none', reason: 'unsupported' };

const streamKey = (deviceId: string, stream: StreamRole) => `${deviceId}/${stream}`;

export class KeyframeSource {
  private readonly held = new Map<string, Held[]>();
  private heldBytes = 0;
  private readonly batches = new Map<string, Batch>();
  private readonly off = new Set<string>();
  private shut = false;
  /** Aborts every request under way when the source is closed. */
  private aborting = new AbortController();
  /** The decodes in a row that failed, by camera stream. */
  private readonly failures = new Map<string, number>();
  private inFlight = 0;
  private clock = 0;
  private made = 0;
  private pumping = false;
  private readonly keepBytes: number;

  constructor(private readonly options: KeyframeSourceOptions) {
    this.keepBytes = options.keepBytes ?? KEEP_BYTES;
  }

  /** The camera's stream cannot be shown here (its codec, or a box without the route): stills instead. */
  unsupported(deviceId: string, stream: StreamRole): boolean {
    return this.off.has(streamKey(deviceId, stream));
  }

  /** How far apart the camera's keyframes are, from those held; `DEFAULT_SPACING_MS` before any. */
  spacing(deviceId: string, stream: StreamRole): number {
    const spans = (this.held.get(streamKey(deviceId, stream)) ?? [])
      .map((each) => each.nextMs - each.keyframeMs)
      .filter((span) => span > 0)
      .sort((a, b) => a - b);
    return spans[Math.floor(spans.length / 2)] ?? DEFAULT_SPACING_MS;
  }

  /**
   * The picture of the camera at a moment: the keyframe at or before it, decoded. `ahead` are
   * moments to fetch in the same request for later (the drag's or the walk's direction). The
   * picture is the caller's: it closes it once it is not shown.
   */
  load(
    deviceId: string,
    stream: StreamRole,
    atMs: number,
    signal: AbortSignal,
    ahead: readonly number[] = [],
  ): Promise<KeyframeResult> {
    if (signal.aborted || this.shut) return Promise.resolve(ABORTED);
    if (this.unsupported(deviceId, stream)) return Promise.resolve(UNSUPPORTED);
    const key = streamKey(deviceId, stream);
    const known = this.find(key, atMs);
    const later = ahead.filter((moment) => this.find(key, moment) === null);
    if (known) {
      if (later.length > 0) this.enqueue(deviceId, stream, null, later);
      return this.picture(deviceId, stream, known, signal);
    }
    return new Promise((resolve) => {
      const waiter: Waiter = { atMs, signal, resolve };
      signal.addEventListener(
        'abort',
        () => {
          resolve(ABORTED);
        },
        { once: true },
      );
      this.enqueue(deviceId, stream, waiter, later);
    });
  }

  /** Everything goes: the decoders and the keyframes held. */
  close(): void {
    this.shut = true;
    // Answers on their way are not waited for: nothing of them is decoded after the session.
    this.aborting.abort();
    this.held.clear();
    this.heldBytes = 0;
    this.batches.clear();
    this.off.clear();
    this.failures.clear();
    this.options.pictures.close();
  }

  /** Answers again after a `close` (a component mounted again); it starts with nothing kept. */
  open(): void {
    if (!this.shut) return;
    this.shut = false;
    this.aborting = new AbortController();
  }

  /** Whether the source is closed now: read again after each wait, as a close may come during it. */
  private closedNow(): boolean {
    return this.shut;
  }

  /** The source was closed (its session ended): it answers nothing more. */
  get isClosed(): boolean {
    return this.shut;
  }

  private find(key: string, atMs: number): Held | null {
    const list = this.held.get(key);
    if (!list) return null;
    for (const each of list) {
      if (each.keyframeMs <= atMs && atMs < each.nextMs) return each;
    }
    return null;
  }

  private enqueue(
    deviceId: string,
    stream: StreamRole,
    waiter: Waiter | null,
    ahead: readonly number[],
  ): void {
    const key = streamKey(deviceId, stream);
    const batch = this.batches.get(key) ?? { deviceId, stream, waiters: [], ahead: new Set() };
    if (waiter) batch.waiters.push(waiter);
    for (const moment of ahead) batch.ahead.add(moment);
    this.batches.set(key, batch);
    // The moments asked in this turn go together.
    if (!this.pumping) {
      this.pumping = true;
      queueMicrotask(() => {
        this.pumping = false;
        this.pump();
      });
    }
  }

  private pump(): void {
    while (this.inFlight < IN_FLIGHT) {
      // Batches someone waits on first, oldest first; then what is fetched ahead.
      const live = [...this.batches.entries()].map(([key, batch]) => {
        batch.waiters = batch.waiters.filter((waiter) => !waiter.signal.aborted);
        return [key, batch] as const;
      });
      const next =
        live.find(([, batch]) => batch.waiters.length > 0) ??
        live.find(([, batch]) => batch.ahead.size > 0);
      if (!next) {
        this.batches.clear();
        return;
      }
      const [key, batch] = next;
      this.batches.delete(key);
      const asked = [...new Set(batch.waiters.map((waiter) => waiter.atMs))];
      const moments = [...asked, ...[...batch.ahead].filter((moment) => !asked.includes(moment))];
      const sent = moments.slice(0, KEYFRAME_MAX_MOMENTS);
      // Waiters past the limit wait for the next request.
      const left = batch.waiters.filter((waiter) => !sent.includes(waiter.atMs));
      if (left.length > 0) {
        this.batches.set(key, { ...batch, waiters: left, ahead: new Set() });
      }
      const waiting = batch.waiters.filter((waiter) => sent.includes(waiter.atMs));
      this.inFlight += 1;
      void this.request(batch.deviceId, batch.stream, sent, waiting).finally(() => {
        this.inFlight -= 1;
        this.pump();
      });
    }
  }

  private async request(
    deviceId: string,
    stream: StreamRole,
    moments: number[],
    waiters: Waiter[],
  ): Promise<void> {
    const key = streamKey(deviceId, stream);
    const settle = (result: (waiter: Waiter) => KeyframeResult | Promise<KeyframeResult>) => {
      for (const waiter of waiters) {
        if (waiter.signal.aborted) continue;
        void Promise.resolve(result(waiter)).then(waiter.resolve);
      }
    };
    // Nobody may abort a request others wait on: it is the box's work, kept for the next ask. Only
    // the source's close aborts it.
    const controller = this.aborting;
    // This request's own close, read again after each wait: a source closed and opened again
    // meanwhile has a new controller, and nothing of this request may reach its new session.
    const given = () => controller.signal.aborted;
    let answer: KeyframeAnswer;
    try {
      answer = await this.options.fetch(
        this.options.address(deviceId, moments, stream),
        controller.signal,
      );
    } catch {
      settle(() => (given() ? ABORTED : { kind: 'none', reason: 'failed' }));
      return;
    }
    if (given()) {
      settle(() => ABORTED);
      return;
    }
    if (answer.status === 429 || answer.status === 503) {
      settle(() => ({ kind: 'none', reason: 'busy' }));
      return;
    }
    if (answer.status === 404 || answer.status === 405) {
      // A box without the route: this camera's stills, as before.
      this.off.add(key);
      settle(() => UNSUPPORTED);
      return;
    }
    if (answer.status !== 200) {
      // A box restarting or refusing for now: the next ask tries again.
      settle(() => ({ kind: 'none', reason: 'failed' }));
      return;
    }
    let records: ReturnType<typeof parseKeyframeAnswer>;
    try {
      records = parseKeyframeAnswer(new Uint8Array(await answer.arrayBuffer()));
    } catch {
      settle(() => (given() ? ABORTED : { kind: 'none', reason: 'failed' }));
      return;
    }
    if (given()) {
      settle(() => ABORTED);
      return;
    }
    const misses = new Map<number, KeyframeResult>();
    for (const record of records) {
      if (record.kind === 'keyframe') {
        const supported = await this.options.pictures.supported(record.config);
        if (given()) {
          settle(() => ABORTED);
          return;
        }
        if (!supported) {
          this.off.add(key);
          settle(() => UNSUPPORTED);
          return;
        }
        this.keep(key, record);
      } else if (record.kind === 'none') {
        misses.set(record.askedMs, {
          kind: 'none',
          reason:
            record.reason === 'no-recording' || record.reason === 'not-yet'
              ? record.reason
              : 'failed',
        });
      }
    }
    settle((waiter) => {
      const found = this.find(key, waiter.atMs);
      if (found) return this.picture(deviceId, stream, found, waiter.signal);
      return misses.get(waiter.atMs) ?? { kind: 'none', reason: 'failed' };
    });
  }

  private keep(
    key: string,
    record: { keyframeMs: number; nextMs: number; config: KeyframeConfig; sample: Uint8Array },
  ): void {
    const list = this.held.get(key) ?? [];
    if (list.some((each) => each.keyframeMs === record.keyframeMs)) return;
    this.clock += 1;
    list.push({
      keyframeMs: record.keyframeMs,
      // A keyframe without a later one known stands for itself only.
      nextMs: Math.max(record.nextMs, record.keyframeMs + 1),
      config: record.config,
      sample: record.sample,
      used: this.clock,
    });
    this.held.set(key, list);
    this.heldBytes += record.sample.byteLength;
    while (this.heldBytes > this.keepBytes) {
      let from: Held[] | null = null;
      let at = -1;
      for (const items of this.held.values()) {
        for (let i = 0; i < items.length; i++) {
          const item = items[i];
          if (item && (from === null || item.used < (from[at]?.used ?? Infinity))) {
            from = items;
            at = i;
          }
        }
      }
      if (from === null) break;
      const [gone] = from.splice(at, 1);
      this.heldBytes -= gone?.sample.byteLength ?? 0;
    }
  }

  private async picture(
    deviceId: string,
    stream: StreamRole,
    held: Held,
    signal: AbortSignal,
  ): Promise<KeyframeResult> {
    // A closed source makes no decoder: its session is over.
    if (this.shut) return ABORTED;
    this.clock += 1;
    held.used = this.clock;
    let decoded: Awaited<ReturnType<KeyframePictures['decode']>>;
    try {
      decoded = await this.options.pictures.decode(held.config, held.sample);
    } catch {
      // A decoder can fail for a while (a browser takes the codecs of a hidden tab back): the next
      // keyframe gets a new one. Only a camera whose keyframes fail again and again goes back to
      // its stills.
      const key = streamKey(deviceId, stream);
      const failures = (this.failures.get(key) ?? 0) + 1;
      this.failures.set(key, failures);
      if (failures < DECODE_FAILURES) return { kind: 'none', reason: 'failed' };
      this.off.add(key);
      return UNSUPPORTED;
    }
    this.failures.delete(streamKey(deviceId, stream));
    const { image } = decoded;
    const close = () => {
      image.close?.();
    };
    if (signal.aborted || this.closedNow()) {
      close();
      return ABORTED;
    }
    this.made += 1;
    return {
      kind: 'picture',
      picture: {
        key: `keyframe:${deviceId}/${stream}/${String(held.keyframeMs)}#${String(this.made)}`,
        image,
        width: decoded.width,
        height: decoded.height,
        close,
      },
      keyframeAt: held.keyframeMs,
      nextAt: held.nextMs,
    };
  }
}

/**
 * The signed-in session's keyframe source (`KeyframeSourceProvider`): null where the stills are
 * used (no WebCodecs, the mocked box, or outside a session).
 */
export const KeyframeSourceContext = createContext<KeyframeSource | null>(null);

/** The keyframe source, or null where the stills are used. */
export function useKeyframeSource(): KeyframeSource | null {
  return useContext(KeyframeSourceContext);
}

/** A keyframe source on the browser's fetch and decoders, asking the box through `api`. */
export function browserKeyframeSource(api: {
  footageKeyframesUrl: (deviceId: string, moments: readonly number[], stream: StreamRole) => string;
}): KeyframeSource {
  return new KeyframeSource({
    fetch: (url, signal) =>
      fetch(url, {
        signal,
        credentials: 'same-origin',
        headers: { Accept: 'application/vnd.bullseye.keyframes' },
      }),
    address: (deviceId, moments, stream) => api.footageKeyframesUrl(deviceId, moments, stream),
    pictures: new KeyframeDecoders(),
  });
}
