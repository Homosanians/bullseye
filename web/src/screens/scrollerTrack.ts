/*
 * What the time scroller's one track says, as plain functions: which stretches are recorded in
 * both qualities and which in low quality only, where footage was lost, and what a pointer
 * resting on the track is told. The scroller only draws what these return.
 */
import type { Coverage, Drop, StreamRole } from '../api/types';
import { toSpans, type Span } from '../video/playbackSchedule';
import { lowQualityBands } from './timeline/lowQualityBands';
import { positionOf, spanOf, type ScaleView } from './timeScale';
import { dropCauseWords } from './timelineWords';

/** `full`: both qualities are recorded. `low`: only low quality (main expired or never kept). */
export type Shade = 'full' | 'low';

export interface TrackBar {
  /** Pixels from the top of the scale. */
  top: number;
  height: number;
  shade: Shade;
  fromMs: number;
  toMs: number;
}

export interface LostTick {
  /** Pixels from the top of the scale: the middle of the lost stretch. */
  top: number;
  fromMs: number;
  toMs: number;
  /** The reason in words, as the tooltip says it. */
  title: string;
}

/** Where each quality has footage. `single` is a camera with one stream, which is both qualities. */
export interface Qualities {
  main: Span[];
  sub: Span[];
  single: boolean;
  /**
   * False when the camera records only its sub stream (`recording.streams`): what it records is
   * everything it should, never "low quality only". Recorded when absent.
   */
  mainRecorded?: boolean;
}

export function qualitiesOf(coverage: Coverage | null, roles: readonly StreamRole[]): Qualities {
  const of = (role: StreamRole) =>
    toSpans(coverage?.streams.find((stream) => stream.role === role)?.ranges ?? []);
  return { main: of('main'), sub: of('sub'), single: roles.length < 2 };
}

/** The stretches recorded in both qualities, and those recorded in low quality only. */
export function shadeSpans(q: Qualities): { full: Span[]; low: Span[] } {
  // A camera with one stream, or one that records only its sub stream: whatever it has is
  // everything there is.
  if (q.single || q.mainRecorded === false)
    return { full: mergeSpans([...q.main, ...q.sub]), low: [] };
  return { full: q.main, low: lowQualityBands(q.main, q.sub, true) };
}

export function mergeSpans(spans: readonly Span[]): Span[] {
  const sorted = [...spans].sort((a, b) => a.startMs - b.startMs);
  const out: Span[] = [];
  for (const span of sorted) {
    const last = out.at(-1);
    if (last && span.startMs <= last.endMs) last.endMs = Math.max(last.endMs, span.endMs);
    else out.push({ ...span });
  }
  return out;
}

/** The track's bars on the view, top first: the parts of the shades that the view shows. */
/**
 * `spans` with the holes narrower than `withinMs` closed: a stall of the high quality stream a
 * second long is no mark on a track whose pixel is a minute (the pointer still tells of it).
 */
export function closeSmallHoles(spans: readonly Span[], withinMs: number): Span[] {
  const out: Span[] = [];
  for (const span of spans) {
    const last = out.at(-1);
    if (last && span.startMs - last.endMs < withinMs) last.endMs = Math.max(last.endMs, span.endMs);
    else out.push({ ...span });
  }
  return out;
}

export function trackBars(q: Qualities, view: ScaleView, heightPx: number): TrackBar[] {
  const bottom = view.topMs - spanOf(view);
  // A hole of the high quality stream narrower than a pixel is not drawn (it would be a hairline of low quality).
  const pixelMs = spanOf(view) / Math.max(1, heightPx);
  const { full, low } = shadeSpans({ ...q, main: closeSmallHoles(q.main, pixelMs) });
  const bars: TrackBar[] = [];
  for (const [shade, spans] of [
    ['full', full],
    ['low', low],
  ] as const) {
    for (const span of spans) {
      if (span.endMs <= bottom || span.startMs >= view.topMs) continue;
      const top = positionOf(Math.min(span.endMs, view.topMs), view, heightPx);
      const end = positionOf(Math.max(span.startMs, bottom), view, heightPx);
      bars.push({
        top,
        height: Math.max(1, end - top),
        shade,
        fromMs: span.startMs,
        toMs: span.endMs,
      });
    }
  }
  return bars.sort((a, b) => a.top - b.top);
}

/** Why footage was lost over a stretch, as a sentence ending: "the disk was too slow". */
function lostWords(drops: readonly Drop[]): string {
  const words = [...new Set(drops.map((drop) => dropCauseWords(drop.cause)))];
  return words.join('; ');
}

/**
 * The red ticks: one for each lost stretch (the drops of both streams that overlap or touch are
 * one stretch), at its middle. Drops that fall off the view are left out.
 */
export function lostTicks(drops: readonly Drop[], view: ScaleView, heightPx: number): LostTick[] {
  const bottom = view.topMs - spanOf(view);
  const stretches: { fromMs: number; toMs: number; drops: Drop[] }[] = [];
  const sorted = drops
    .map((drop) => ({ drop, fromMs: Date.parse(drop.start), toMs: Date.parse(drop.end) }))
    .filter((item) => Number.isFinite(item.fromMs) && item.toMs > item.fromMs)
    .sort((a, b) => a.fromMs - b.fromMs);
  for (const item of sorted) {
    const last = stretches.at(-1);
    if (last && item.fromMs <= last.toMs) {
      last.toMs = Math.max(last.toMs, item.toMs);
      last.drops.push(item.drop);
    } else {
      stretches.push({ fromMs: item.fromMs, toMs: item.toMs, drops: [item.drop] });
    }
  }
  return stretches
    .filter((stretch) => stretch.toMs > bottom && stretch.fromMs < view.topMs)
    .map((stretch) => ({
      top: positionOf((stretch.fromMs + stretch.toMs) / 2, view, heightPx),
      fromMs: stretch.fromMs,
      toMs: stretch.toMs,
      title: `Footage lost: ${lostWords(stretch.drops)}`,
    }))
    .sort((a, b) => a.top - b.top);
}

const within = (spans: readonly Span[], ms: number) =>
  spans.some((span) => ms >= span.startMs && ms < span.endMs);

/** What a pointer on the track at `ms` is told: the quality there, or that it was lost, or nothing. */
export function describeTrackAt(
  q: Qualities,
  drops: readonly Drop[],
  ms: number,
  nowMs: number,
  /** How far either side of the pointer a lost stretch still counts, for a tick a pixel thin. */
  toleranceMs = 0,
): string {
  if (ms > nowMs) return 'In the future';
  const lost = drops.filter(
    (drop) => Date.parse(drop.start) < ms + toleranceMs && Date.parse(drop.end) > ms - toleranceMs,
  );
  if (lost.length > 0) return `Lost: ${lostWords(lost)}`;
  const main = within(q.main, ms);
  const sub = within(q.sub, ms);
  if (q.single || q.mainRecorded === false) return main || sub ? 'Recorded' : 'Nothing recorded';
  if (main && sub) return 'Both qualities';
  if (sub) return 'Low quality only';
  if (main) return 'High quality only';
  return 'Nothing recorded';
}

/**
 * Whether high quality exists at `ms`. True when the answer does not say (a moment outside the
 * range it was asked for), so that a control is not disabled on a guess.
 */
export function highQualityAt(
  q: Qualities,
  asked: { fromMs: number; toMs: number } | null,
  ms: number,
): boolean {
  if (q.single) return true;
  if (asked === null || ms < asked.fromMs || ms >= asked.toMs) return true;
  return within(q.main, ms);
}

/** Whether low quality exists at `ms`: the same, for the other stream. */
export function lowQualityAt(
  q: Qualities,
  asked: { fromMs: number; toMs: number } | null,
  ms: number,
): boolean {
  if (q.single) return true;
  if (asked === null || ms < asked.fromMs || ms >= asked.toMs) return true;
  return within(q.sub, ms);
}

/** A small thing that happened at a moment (Phase 2: motion, a person, a doorbell). */
export interface ScrollerEvent {
  timeMs: number;
  /** The event source's kind; sources are never merged into one category. */
  kind: string;
  /** Shown instead of the dot at close zoom. */
  thumbnailUrl?: string;
}

/** Whether `role` has footage at `ms`; false when the answer does not say. */
export function hasFootageAt(q: Qualities, role: StreamRole, ms: number): boolean {
  return within(role === 'main' ? q.main : q.sub, ms);
}
