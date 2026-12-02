/*
 * The maths of the step and speed controls in Playback, apart from the screen: the list of
 * steps and what is remembered, how long one frame is, where a step lands (in a gap too) and
 * which recordings lie before and after a moment. All of it is pure, so it is tested alone.
 */
import type { Coverage } from '../api/types';
import { around, toSpans, type Span } from '../video/playbackSchedule';
import { decodedRate, MAX_DECODED_RATE } from '../video/recordedPlayer';
import { mergeSpans } from './scrollerTrack';

export const SECOND = 1000;
export const MINUTE = 60 * SECOND;

/** One frame when neither the stream's metadata nor the picture says how long it is. */
export const FALLBACK_FRAME_MS = 40;

export type StepId = 'frame' | '1s' | '5s' | '10s' | '30s' | '1m' | '10m';
export type StepDirection = 'back' | 'forward';

export interface StepOption {
  id: StepId;
  /** In the menu and the tooltip. */
  label: string;
  /** On the button, after the sign: "−10s". */
  short: string;
  /** For the accessible name: "Back 10 seconds". Null: one frame, whose length varies. */
  ms: number | null;
  spoken: string;
}

const TEN_SECONDS: StepOption = {
  id: '10s',
  label: '10 s',
  short: '10s',
  ms: 10 * SECOND,
  spoken: '10 seconds',
};

export const STEPS: readonly StepOption[] = [
  { id: 'frame', label: '1 frame', short: '1f', ms: null, spoken: '1 frame' },
  { id: '1s', label: '1 s', short: '1s', ms: SECOND, spoken: '1 second' },
  { id: '5s', label: '5 s', short: '5s', ms: 5 * SECOND, spoken: '5 seconds' },
  TEN_SECONDS,
  { id: '30s', label: '30 s', short: '30s', ms: 30 * SECOND, spoken: '30 seconds' },
  { id: '1m', label: '1 min', short: '1m', ms: MINUTE, spoken: '1 minute' },
  { id: '10m', label: '10 min', short: '10m', ms: 10 * MINUTE, spoken: '10 minutes' },
];

export const DEFAULT_STEP: StepId = '10s';

export function stepOf(id: StepId): StepOption {
  return STEPS.find((step) => step.id === id) ?? TEN_SECONDS;
}

function isStepId(value: unknown): value is StepId {
  return STEPS.some((step) => step.id === value);
}

const STORAGE_KEY = 'bullseye.playback.step';
/** Where each button kept its own step before both shared one: the back one's moves over once. */
const OLD_BACK_KEY = 'bullseye.playback.step.back';
const OLD_FORWARD_KEY = 'bullseye.playback.step.forward';

/**
 * The one step that back and forward share, as this browser remembers it,
 * or the default. The back button's old step becomes the shared one, once, and the old keys go.
 * Storage may be missing or full.
 */
export function readStep(): StepId {
  try {
    const storage = window.localStorage;
    const old = storage.getItem(OLD_BACK_KEY);
    if (old !== null || storage.getItem(OLD_FORWARD_KEY) !== null) {
      if (isStepId(old) && !isStepId(storage.getItem(STORAGE_KEY))) {
        storage.setItem(STORAGE_KEY, old);
      }
      storage.removeItem(OLD_BACK_KEY);
      storage.removeItem(OLD_FORWARD_KEY);
    }
    const stored = storage.getItem(STORAGE_KEY);
    return isStepId(stored) ? stored : DEFAULT_STEP;
  } catch {
    return DEFAULT_STEP;
  }
}

export function writeStep(id: StepId): void {
  try {
    window.localStorage.setItem(STORAGE_KEY, id);
  } catch {
    // Not remembered; the step still holds for this visit.
  }
}

/**
 * The step one place along `steps` (a larger one for +1), kept at its ends: the wheel over a step
 * button. A step the list does not have (a frame, in live's list) starts from the default.
 */
export function stepAlong(
  id: StepId,
  direction: 1 | -1,
  steps: readonly StepOption[] = STEPS,
): StepId {
  let at = steps.findIndex((step) => step.id === id);
  if (at < 0)
    at = Math.max(
      0,
      steps.findIndex((step) => step.id === DEFAULT_STEP),
    );
  const next = Math.min(steps.length - 1, Math.max(0, at + direction));
  return steps[next]?.id ?? id;
}

// ---------- Speed ----------

/**
 * The speeds of the menu on a computer. Browsers allow a playbackRate up to 16
 * (MAX_DECODED_RATE); from KEYFRAME_SPEED on, the
 * one-camera view shows keyframes only (`video/keyframeWalk.ts`).
 */
export const SPEEDS = [0.25, 0.5, 1, 2, 4, 8, 16, 32, 64, 128] as const;
export type PlaybackSpeed = (typeof SPEEDS)[number];

export { decodedRate, MAX_DECODED_RATE };

/** From this speed on the picture is a walk of keyframes, not the decoded video. */
export const KEYFRAME_SPEED = 32;

export function isKeyframeSpeed(speed: number): boolean {
  return speed >= KEYFRAME_SPEED;
}

/**
 * The speeds of the grid's bar: up to 16×. Every tile of the grid would walk its own keyframes,
 * and the box makes a few stills at a time for a session.
 */
export const GRID_SPEEDS = SPEEDS.filter((speed) => !isKeyframeSpeed(speed));

/** The speeds of the menu on a phone held upright. */
export const PHONE_SPEEDS = [1, 2, 4, 8] as const;
export type PhoneSpeed = (typeof PHONE_SPEEDS)[number];

/** The phone's speed nearest to `speed`, by ratio (0.5× is 1×, 16× is 8×); a tie goes to the slower. */
export function nearestPhoneSpeed(speed: number): PhoneSpeed {
  if (!Number.isFinite(speed) || speed <= 0) return 1;
  let nearest: PhoneSpeed = 1;
  for (const candidate of PHONE_SPEEDS) {
    if (Math.abs(Math.log2(candidate / speed)) < Math.abs(Math.log2(nearest / speed))) {
      nearest = candidate;
    }
  }
  return nearest;
}

/** "1×", "0.25×". */
export function speedText(speed: number): string {
  return `${String(speed)}×`;
}

/**
 * The speed one place along `speeds`, kept at its ends. A speed the list does not have goes to the
 * list's speed nearest to it (64× in the grid's list is 16×).
 */
export function nextSpeed(
  speed: number,
  direction: 1 | -1,
  speeds: readonly PlaybackSpeed[] = SPEEDS,
): PlaybackSpeed {
  const at = speeds.findIndex((candidate) => candidate === speed);
  if (at < 0) {
    const nearest = speeds.reduce<PlaybackSpeed>(
      (best, each) =>
        Math.abs(Math.log2(each / speed)) < Math.abs(Math.log2(best / speed)) ? each : best,
      1,
    );
    return Number.isFinite(speed) && speed > 0 ? nearest : 1;
  }
  const to = Math.min(speeds.length - 1, Math.max(0, at + direction));
  return speeds[to] ?? 1;
}

/**
 * The speed one wheel notch along `speeds` (sorted, slowest first), kept at its ends. A speed the
 * list does not have (16× on the phone's list) goes to the nearest listed one in the wheel's
 * direction (up from 16× nothing, so 8×; down from 3× to 2×), so no notch is lost.
 */
export function wheelSpeedOf(
  speed: number,
  direction: 1 | -1,
  speeds: readonly PlaybackSpeed[],
): PlaybackSpeed {
  if (speeds.some((each) => each === speed)) return nextSpeed(speed, direction, speeds);
  const toward =
    direction > 0
      ? speeds.filter((each) => each > speed).at(0)
      : speeds.filter((each) => each < speed).at(-1);
  return toward ?? nextSpeed(speed, direction, speeds);
}

// ---------- One frame ----------

/**
 * Measures the picture's frame interval from the video's frame callback: the gaps between the
 * media times of frames presented one after the other. The median of the last few, so that a
 * dropped frame or a seek does not count. Pure; the player of the screen feeds it.
 */
export class FrameMeter {
  private last: { mediaTime: number; presented: number } | null = null;
  private readonly gaps: number[] = [];

  /** A frame was presented. `presented` is the count the callback's metadata carries, if any. */
  sample(mediaTimeS: number, presented?: number): void {
    const before = this.last;
    this.last = { mediaTime: mediaTimeS, presented: presented ?? Number.NaN };
    if (before === null) return;
    // A seek or a stall: the frame before was not the one just before this.
    if (presented !== undefined && presented - before.presented !== 1) return;
    const gap = (mediaTimeS - before.mediaTime) * SECOND;
    // Between 1000 and 5 frames a second; anything else is a jump, not a frame.
    if (gap < 5 || gap > 200) return;
    this.gaps.push(gap);
    if (this.gaps.length > 9) this.gaps.shift();
  }

  /** The interval in milliseconds, or null until enough frames have been seen. */
  get ms(): number | null {
    if (this.gaps.length < 3) return null;
    const sorted = [...this.gaps].sort((a, b) => a - b);
    return sorted[Math.floor(sorted.length / 2)] ?? null;
  }

  reset(): void {
    this.last = null;
    this.gaps.length = 0;
  }
}

/**
 * How long one frame is: from the stream's frame rate when the box measured it (the coverage's
 * stream metadata), else what the picture's frame callback measured, else 40 ms.
 */
export function frameDurationMs(
  declaredFps: number | null | undefined,
  measuredMs: number | null,
): number {
  if (
    declaredFps !== null &&
    declaredFps !== undefined &&
    Number.isFinite(declaredFps) &&
    declaredFps > 0
  ) {
    return SECOND / declaredFps;
  }
  if (measuredMs !== null && Number.isFinite(measuredMs) && measuredMs > 0) return measuredMs;
  return FALLBACK_FRAME_MS;
}

// ---------- Where a step lands ----------

/** The footage of every stream of a coverage, merged: footage of either quality is footage. */
export function footageOf(coverage: Coverage | null): Span[] | null {
  if (coverage === null) return null;
  return mergeSpans(coverage.streams.flatMap((stream) => toSpans(stream.ranges)));
}

export interface StepInput {
  /** The moment the picture is at. */
  from: number;
  /** Negative for back. */
  deltaMs: number;
  frameMs: number;
  /** The footage the coverage held says there is, in time order, merged; null when it is not known. */
  footage: readonly Span[] | null;
  /** The range the footage was loaded for: outside it nothing is known. */
  loaded: { fromMs: number; toMs: number } | null;
  /** The latest moment a step may reach: now. */
  nowMs: number;
}

/**
 * Where a step ends. Inside footage, exactly where it says. Landing in a gap, as a seek into
 * one does: forward goes to the start of the next footage, backward to the last frame of the
 * footage before. Where the coverage cannot say (not loaded there, or no footage on that side),
 * the target is left as asked and the player decides.
 */
export function stepTarget({ from, deltaMs, frameMs, footage, loaded, nowMs }: StepInput): number {
  const target = deltaMs > 0 ? Math.min(from + deltaMs, nowMs) : from + deltaMs;
  if (footage === null || loaded === null) return target;
  if (target < loaded.fromMs || target >= loaded.toMs) return target;
  const near = around(footage, target);
  if (near.inside) return target;
  if (deltaMs > 0) return near.nextStartMs ?? target;
  if (near.previousEndMs === null) return target;
  // The last frame of the footage, not its end (which is the gap).
  const previous = footage.find((span) => span.endMs === near.previousEndMs);
  return Math.max(previous?.startMs ?? near.previousEndMs - frameMs, near.previousEndMs - frameMs);
}

// ---------- Recordings before and after ----------

/** How far before the end of earlier footage "Previous recording" lands, so that it plays a while. */
export const PREVIOUS_LEAD_MS = 10 * SECOND;

export interface Neighbours {
  /** Where the next recording starts, or null when nothing later is known. */
  next: number | null;
  /** Where to land in the recording before, when the moment is in a gap; null otherwise. */
  previous: number | null;
  /** The end of that earlier recording: the time its button shows. */
  previousEnd: number | null;
  /** The moment has no footage under it (as far as the coverage says). */
  inGap: boolean;
  /** Where "after the moment" starts: the end of the footage the moment is in, or the moment. */
  anchor: number;
}

/**
 * The recordings around a moment in the coverage held. In footage, "next" is the footage after
 * the stretch the moment is in; in a gap it is the footage after the moment. "Previous" is for
 * a gap only. Where the coverage has nothing on a side, that side is null: the screen may ask
 * the box for more.
 */
export function neighboursIn(footage: readonly Span[], at: number): Neighbours {
  const near = around(footage, at);
  if (near.inside) {
    const span = footage.find((each) => each.startMs <= at && at < each.endMs);
    const next = footage.find((each) => each.startMs > (span?.endMs ?? at));
    return {
      next: next?.startMs ?? null,
      previous: null,
      previousEnd: null,
      inGap: false,
      anchor: span?.endMs ?? at,
    };
  }
  const previous = footage.findLast((span) => span.endMs <= at);
  return {
    next: near.nextStartMs,
    previous: previous ? Math.max(previous.startMs, previous.endMs - PREVIOUS_LEAD_MS) : null,
    previousEnd: previous?.endMs ?? null,
    inGap: true,
    anchor: at,
  };
}
