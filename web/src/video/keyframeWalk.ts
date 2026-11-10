/*
 * Playback at 32× and above: no
 * browser decodes that fast (Chromium refuses a playbackRate over 16), and no one could follow every
 * frame. So the picture is a walk of keyframes instead of the video: the clock moves at the speed
 * over the footage, skipping its gaps as playback does, and at each step of the display rate
 * (WALK_PICTURE_MS) the box's still of that moment is shown: a JPEG of the keyframe at or before it
 * (`footage/still`, through the app's one StillLoader). The steps are on a fixed grid from where
 * the walk began, so the next few are asked for ahead (WALK_AHEAD) and come in time.
 *
 * A picture is shown once its step is reached, never one older than the one on screen and never
 * the same keyframe twice: an answer that comes late is dropped, and a busy box skips a step
 * rather than queue it. At now, or at the segment being written (which has no still yet, 409), the
 * walk ends and says so (`onEdge`): the decoded player takes over there.
 *
 * Where this browser decodes the camera's keyframes (WebCodecs, `keyframeSource.ts`), a step's
 * picture is the recording's own keyframe, decoded here, instead of the box's still: the box
 * makes no picture, so 64× and 128× keep up. Its picture's address is then the keyframe's key.
 */
import type { StillResult } from '../search/stills';
import type { DecodedPicture } from './keyframeDecoder';
import { around, type Span } from './playbackSchedule';

/** One picture every this long: eight a second. */
export const WALK_PICTURE_MS = 125;
/** The steps after the one due that are asked for ahead. */
export const WALK_AHEAD = 2;
/** The steps asked for ahead when this browser decodes the keyframes: they cost the box no picture. */
export const WALK_AHEAD_DECODED = 5;

/**
 * The most pictures the walk holds at once: the one shown, the steps asked ahead and those still
 * on their way. Its pictures are its own (`StillLoader.loadOwn`), never among the 200 the app
 * keeps for the strip and Search, which a walk of eight a second would push out in 25 s.
 */
export const WALK_PICTURES_KEPT = 8;

/** A picture of the walk: a still's object address, or a keyframe decoded here. */
export type WalkPicture = string | DecodedPicture;

const keyOfPicture = (picture: WalkPicture): string =>
  typeof picture === 'string' ? picture : picture.key;

/** Lets go of a picture: a still's address is revoked, a decoded keyframe closed. */
function letGoOf(picture: WalkPicture): void {
  if (typeof picture !== 'string') picture.close();
  // A test's page may have no object addresses.
  else if (picture.startsWith('blob:')) URL.revokeObjectURL(picture);
}

/**
 * The walk's own pictures (object addresses, or keyframes decoded here): the oldest go past
 * WALK_PICTURES_KEPT, never the one shown.
 */
export class WalkPictures {
  private readonly held: WalkPicture[] = [];
  private shown: string | null = null;

  constructor(private readonly revoke: (picture: WalkPicture) => void = letGoOf) {}

  get size(): number {
    return this.held.length;
  }

  add(picture: WalkPicture): void {
    this.held.push(picture);
    while (this.held.length > WALK_PICTURES_KEPT) {
      const at = this.held.findIndex((each) => keyOfPicture(each) !== this.shown);
      if (at < 0) return;
      const [gone] = this.held.splice(at, 1);
      if (gone !== undefined) this.revoke(gone);
    }
  }

  /** The picture held under an address or key, if it is still held. */
  get(key: string): WalkPicture | null {
    return this.held.find((each) => keyOfPicture(each) === key) ?? null;
  }

  /** The picture on screen now (its address or key): kept until another is shown. */
  show(key: string): void {
    this.shown = key;
  }

  /** The walk is over: every picture goes. */
  clear(): void {
    for (const picture of this.held.splice(0)) this.revoke(picture);
    this.shown = null;
  }
}

/** The footage the walk goes over, and the range it is known for (beyond it nothing is known). */
export interface WalkFootage {
  spans: readonly Span[];
  loaded: { fromMs: number; toMs: number };
}

/**
 * Where `deltaMs` of footage from `fromMs` ends: a gap is crossed at no cost, as playback skips it;
 * past the last footage known in the loaded range, the rest of the range is a gap too; outside the
 * loaded range (or without footage) it is plain time.
 */
export function walkThrough(
  spans: readonly Span[] | null,
  loaded: { fromMs: number; toMs: number } | null,
  fromMs: number,
  deltaMs: number,
): number {
  if (spans === null || loaded === null) return fromMs + deltaMs;
  let at = fromMs;
  let left = deltaMs;
  // Each turn crosses a gap or walks to the end of a stretch: at most two turns per span.
  for (let turns = 0; turns <= 2 * spans.length + 1; turns++) {
    if (at < loaded.fromMs || at >= loaded.toMs) return at + left;
    const near = around(spans, at);
    if (!near.inside) {
      at =
        near.nextStartMs !== null && near.nextStartMs < loaded.toMs
          ? near.nextStartMs
          : loaded.toMs;
      continue;
    }
    const span = spans.find((each) => each.startMs <= at && at < each.endMs);
    const room = (span?.endMs ?? at) - at;
    if (left < room) return at + left;
    left -= room;
    at += room;
  }
  return at + left;
}

export interface KeyframeWalkOptions {
  /** The wall clock the speed is measured against (`performance.now`). */
  now: () => number;
  /** The newest moment there may be footage: `Date.now`. */
  nowMs: () => number;
  /** The footage held now (the scroller's coverage); null where it is not known. */
  footage: () => WalkFootage | null;
  /** The still of a moment: the picture of the keyframe at or before it. */
  load: (atMs: number, signal: AbortSignal) => Promise<StillResult>;
  /** The walk's moment, at every tick. */
  onTime: (timeMs: number) => void;
  /** A keyframe to show: its picture's address and the step it was asked for. */
  onPicture: (url: string, atMs: number) => void;
  /** The walk reached now or the segment being written, at this moment; it has stopped. */
  onEdge: (atMs: number) => void;
  setTimer?: (work: () => void, ms: number) => unknown;
  clearTimer?: (timer: unknown) => void;
  /** The steps asked for ahead of the one due, now; `WALK_AHEAD` unless said. */
  ahead?: () => number;
}

interface Asked {
  controller: AbortController;
  result: StillResult | null;
}

export class KeyframeWalk {
  /** The moment the steps are counted from, and when (wall clock) the walk stood there. */
  private anchorMs: number;
  private since: number;
  private speed: number;
  private stopped = false;
  private isPaused: boolean;
  private timer: unknown = null;
  /** The steps asked for, by moment. */
  private readonly asked = new Map<number, Asked>();
  /** The step and the keyframe of the picture on screen. */
  private shownStep = Number.NEGATIVE_INFINITY;
  private shownKeyframe = Number.NEGATIVE_INFINITY;
  /** The step a seek asked for: shown when it comes, whether the walk is paused or not. */
  private wanted: number | null = null;

  constructor(
    private readonly options: KeyframeWalkOptions,
    startMs: number,
    speed: number,
    paused = false,
  ) {
    this.anchorMs = startMs;
    this.since = options.now();
    this.speed = speed;
    this.isPaused = paused;
    this.seek(startMs);
  }

  get paused(): boolean {
    return this.isPaused;
  }

  /** The walk's moment now. */
  get timeMs(): number {
    if (this.isPaused) return this.anchorMs;
    return this.stepAt((this.options.now() - this.since) * this.speed);
  }

  /** From here on, at this speed. */
  setSpeed(speed: number): void {
    if (speed === this.speed) return;
    this.reanchor(this.timeMs);
    this.speed = speed;
  }

  pause(): void {
    if (this.isPaused || this.stopped) return;
    this.reanchor(this.timeMs);
    this.isPaused = true;
    this.clearTick();
  }

  resume(): void {
    if (!this.isPaused || this.stopped) return;
    this.isPaused = false;
    this.since = this.options.now();
    this.startTick();
  }

  /** On from `timeMs` (a gap goes to the next footage): its keyframe is shown when it comes, even paused. */
  seek(timeMs: number): void {
    if (this.stopped) return;
    const start = this.stepAt(0, timeMs);
    this.reanchor(start);
    this.dropAsked(() => true);
    this.shownStep = Number.NEGATIVE_INFINITY;
    this.shownKeyframe = Number.NEGATIVE_INFINITY;
    this.wanted = start;
    this.options.onTime(start);
    this.ask(start);
    this.clearTick();
    if (!this.isPaused) this.startTick();
  }

  stop(): void {
    this.stopped = true;
    this.clearTick();
    this.dropAsked(() => true);
  }

  private reanchor(atMs: number): void {
    this.anchorMs = atMs;
    this.since = this.options.now();
  }

  /** The moment `walkedMs` of footage on from `fromMs` (the anchor by default). */
  private stepAt(walkedMs: number, fromMs = this.anchorMs): number {
    const held = this.options.footage();
    return walkThrough(held?.spans ?? null, held?.loaded ?? null, fromMs, walkedMs);
  }

  /** The moment of step `n` of the grid from the anchor. */
  private step(n: number): number {
    return this.stepAt(n * WALK_PICTURE_MS * this.speed);
  }

  private startTick(): void {
    const set = this.options.setTimer ?? ((work, ms) => setInterval(work, ms));
    this.timer = set(() => {
      this.tick();
    }, WALK_PICTURE_MS);
  }

  private clearTick(): void {
    if (this.timer === null) return;
    const clear =
      this.options.clearTimer ??
      ((timer) => {
        clearInterval(timer as ReturnType<typeof setInterval>);
      });
    clear(this.timer);
    this.timer = null;
  }

  private tick(): void {
    if (this.stopped || this.isPaused) return;
    const edge = this.options.nowMs();
    const elapsed = this.options.now() - this.since;
    const at = this.stepAt(elapsed * this.speed);
    if (at >= edge) {
      this.end(edge);
      return;
    }
    this.options.onTime(at);
    const due = Math.floor(elapsed / WALK_PICTURE_MS);
    const ahead = this.options.ahead?.() ?? WALK_AHEAD;
    for (let n = due; n <= due + ahead; n++) {
      const step = this.step(n);
      if (step < edge) this.ask(step);
    }
    this.showDue(at);
  }

  private ask(step: number): void {
    if (this.asked.has(step) || step <= this.shownStep) return;
    const controller = new AbortController();
    const entry: Asked = { controller, result: null };
    this.asked.set(step, entry);
    void this.options.load(step, controller.signal).then((result) => {
      if (this.stopped || this.asked.get(step) !== entry) return;
      entry.result = result;
      this.showDue(this.isPaused ? this.anchorMs : this.timeMs);
    });
  }

  /** Shows the newest answer whose step is reached, and lets go of every one before it. */
  private showDue(atMs: number): void {
    let best: { step: number; result: StillResult } | null = null;
    for (const [step, entry] of this.asked) {
      if (entry.result === null || (step > atMs && step !== this.wanted)) continue;
      if (best === null || step > best.step) best = { step, result: entry.result };
    }
    if (best === null) return;
    const { step, result } = best;
    if (this.wanted !== null && step >= this.wanted) this.wanted = null;
    // Everything up to the newest answer is done with: what comes later for it is late.
    this.dropAsked((each) => each <= step);
    if (result.kind === 'none') {
      if (result.reason === 'not-yet') this.end(step);
      return;
    }
    this.shownStep = step;
    const keyframe = result.keyframeAt ?? step;
    if (keyframe <= this.shownKeyframe) return;
    this.shownKeyframe = keyframe;
    this.options.onPicture(result.url, step);
  }

  private dropAsked(which: (step: number) => boolean): void {
    for (const [step, entry] of this.asked) {
      if (!which(step)) continue;
      if (entry.result === null) entry.controller.abort();
      this.asked.delete(step);
    }
  }

  private end(atMs: number): void {
    if (this.stopped) return;
    // The walk stands where it ended.
    this.reanchor(atMs);
    this.isPaused = true;
    this.stop();
    this.options.onEdge(atMs);
  }
}
