import { TRACE_GATE_DUE } from '../../api/types';
import type { StripSeries, StripTrack } from './replayTrace';

/*
 * Where a replay strip draws each thing, as fractions of the span along it (0 at the span's
 * start, 1 at its end) and of a lane's height. Only the span is drawn: the pre-roll before it, and
 * anything after it, are cut off (the pre-roll warms the tracker; it is never shown).
 */

/** The span the strip shows, in the player's time: the range the replay was asked for. */
export interface StripSpan {
  fromMs: number;
  toMs: number;
}

export interface StripPoint {
  x: number;
  y: number;
}

/** A stretch along the strip. */
export interface StripStretch {
  from: number;
  to: number;
}

/** A run of frames the detector was woken for, by one cause (`TRACE_GATE_DUE`). */
export interface GateBand extends StripStretch {
  cause: string;
}

export interface TrackBar extends StripStretch {
  /** The track's own key in the series (`trackKey`). */
  key: string;
  track: number;
  weak: boolean;
  row: number;
  confirmed: number | null;
  reported: number | null;
}

export interface StripLayout {
  /**
   * The changed share, 0 at the lane's foot and 1 at its head, and the wake line on the same
   * scale; each in pieces, broken where there is no footage or no sample.
   */
  motion: StripPoint[][];
  wake: StripPoint[][];
  /** The woken runs; a frame skipped for the rate inside one belongs to it. */
  gate: GateBand[];
  /** A tick for each frame that went to the detector. */
  ticks: number[];
  /** The best score of each frame (0 to 1), and Least score; in pieces, broken where there is no footage or the detector slept. */
  score: StripPoint[][];
  least: StripPoint[][];
  tracks: TrackBar[];
  /** How many rows the track bars take: tracks that never overlap share one. */
  trackRows: number;
  gaps: StripStretch[];
}

/** Two woken runs further apart than this are two (a stretch with no frames between them). */
const RUN_JOIN_MS = 1_000;

/** The head of the motion lane: a little over the larger of the highest share and the wake line. */
function motionScale(series: StripSeries): number {
  let most = 0;
  for (const sample of series.motion) most = Math.max(most, sample.share, sample.wake);
  return most > 0 ? most * 1.25 : 1;
}

/** Each run of frames the detector was woken for, by its cause; a frame skipped for the rate joins the run it is in. */
function wokenRuns(series: StripSeries): GateBand[] {
  const runs: GateBand[] = [];
  let open: GateBand | null = null;
  for (const run of series.gate) {
    const due = TRACE_GATE_DUE.includes(run.cause);
    const near = open !== null && run.fromMs - open.to <= RUN_JOIN_MS;
    if (due) {
      if (open !== null && near && open.cause === run.cause) {
        open.to = run.toMs;
      } else {
        open = { from: run.fromMs, to: run.toMs, cause: run.cause };
        runs.push(open);
      }
    } else if (run.cause === 'rate' && open !== null && near) {
      // Woken, but too soon after the last frame for the rate: still the same run.
      open.to = run.toMs;
    } else {
      open = null;
    }
  }
  return runs;
}

/** The track bars in rows: each in the first row whose last bar ended before it began. */
function trackRows(tracks: readonly StripTrack[]): {
  placed: { track: StripTrack; row: number }[];
  rows: number;
} {
  const ends: number[] = [];
  const placed = [...tracks]
    .sort((a, b) => a.fromMs - b.fromMs || a.track - b.track)
    .map((track) => {
      let row = ends.findIndex((end) => end < track.fromMs);
      if (row === -1) {
        row = ends.length;
        ends.push(track.toMs);
      } else ends[row] = track.toMs;
      return { track, row };
    });
  return { placed, rows: ends.length };
}

/**
 * The strip's drawing of `series` over `span`: everything in fractions along the span, cut to
 * it. `weak` draws the weak tracks' bars too (the overlay's weak layer).
 */
export function layoutStrip(
  series: StripSeries,
  span: StripSpan,
  { weak = false }: { weak?: boolean } = {},
): StripLayout {
  const length = Math.max(1, span.toMs - span.fromMs);
  const along = (ms: number) => (ms - span.fromMs) / length;
  const inSpan = (ms: number) => ms >= span.fromMs && ms <= span.toMs;
  const clip = (fromMs: number, toMs: number): StripStretch | null => {
    const from = Math.max(fromMs, span.fromMs);
    const to = Math.min(toMs, span.toMs);
    return to > from ? { from: along(from), to: along(to) } : null;
  };

  const head = motionScale(series);
  const motionSamples = series.motion.filter((sample) => inSpan(sample.atMs));
  const detector = series.detector.filter((frame) => inSpan(frame.atMs));

  const gate: GateBand[] = [];
  for (const run of wokenRuns(series)) {
    const piece = clip(run.from, run.to);
    if (piece !== null) gate.push({ ...piece, cause: run.cause });
  }

  const shown = series.tracks.filter((track) => weak || !track.weak);
  const { placed, rows } = trackRows(
    shown.filter((track) => track.toMs >= span.fromMs && track.fromMs <= span.toMs),
  );
  const mark = (ms: number | null) => (ms !== null && inSpan(ms) ? along(ms) : null);
  const tracks: TrackBar[] = placed.flatMap(({ track, row }) => {
    // A track seen on one frame only still gets a sliver of a bar.
    const piece = clip(track.fromMs, Math.max(track.toMs, track.fromMs + 1));
    if (piece === null) return [];
    return [
      {
        ...piece,
        key: trackKey(track),
        track: track.track,
        weak: track.weak,
        row,
        confirmed: mark(track.confirmedMs),
        reported: mark(track.reportedMs),
      },
    ];
  });

  // Lines break where there is no footage; motion also where it was not sampled (nothing decoded),
  // the score also where the detector slept.
  const gaps = series.gaps.flatMap((gap) => clip(gap.fromMs, gap.toMs) ?? []);
  const motionLine = motionSamples.map((sample) => ({
    x: along(sample.atMs),
    y: sample.share / head,
  }));
  const motionBreaks = [...gaps, ...unsampled(motionLine)];
  const scoreBreaks = [...gaps, ...asleep(gate)];

  return {
    motion: split(motionLine, motionBreaks),
    wake: split(
      motionSamples.map((sample) => ({ x: along(sample.atMs), y: sample.wake / head })),
      motionBreaks,
    ),
    gate,
    ticks: detector.map((frame) => along(frame.atMs)),
    score: split(
      detector
        .filter((frame) => frame.best !== null)
        .map((frame) => ({ x: along(frame.atMs), y: frame.best ?? 0 })),
      scoreBreaks,
    ),
    least: split(
      detector
        .filter((frame) => frame.least !== null)
        .map((frame) => ({ x: along(frame.atMs), y: frame.least ?? 0 })),
      scoreBreaks,
    ),
    tracks,
    trackRows: rows,
    gaps,
  };
}

/** A line cut into pieces wherever a break lies between two of its points. */
export function split(
  points: readonly StripPoint[],
  breaks: readonly StripStretch[],
): StripPoint[][] {
  const pieces: StripPoint[][] = [];
  let piece: StripPoint[] = [];
  let last: StripPoint | null = null;
  for (const point of points) {
    const from = last?.x;
    if (from !== undefined && breaks.some((cut) => cut.from < point.x && cut.to > from)) {
      pieces.push(piece);
      piece = [];
    }
    piece.push(point);
    last = point;
  }
  if (piece.length > 0) pieces.push(piece);
  return pieces;
}

/** Where the detector slept within the span: between the woken runs, and before and after them. */
function asleep(gate: readonly GateBand[]): StripStretch[] {
  const out: StripStretch[] = [];
  let at = 0;
  for (const band of [...gate].sort((a, b) => a.from - b.from)) {
    if (band.from > at) out.push({ from: at, to: band.from });
    at = Math.max(at, band.to);
  }
  if (at < 1) out.push({ from: at, to: 1 });
  return out;
}

/** Stretches where motion was not sampled: steps between samples over three times the usual one. */
function unsampled(points: readonly StripPoint[]): StripStretch[] {
  if (points.length < 3) return [];
  const steps = points.slice(1).map((point, index) => point.x - (points[index]?.x ?? 0));
  const usual = [...steps].sort((a, b) => a - b)[steps.length >> 1] ?? 0;
  const out: StripStretch[] = [];
  steps.forEach((step, index) => {
    if (usual > 0 && step > usual * 3) {
      out.push({ from: points[index]?.x ?? 0, to: points[index + 1]?.x ?? 0 });
    }
  });
  return out;
}

/** A track's key: a weak track and a camera track may share a number. */
export function trackKey(track: Pick<StripTrack, 'track' | 'weak'>): string {
  return `${track.weak ? 'w' : 'c'}${String(track.track)}`;
}

/** The woken run `atMs` lies in (its start and cause), or null while the detector slept. */
export function wokenAt(series: StripSeries, atMs: number): GateBand | null {
  return wokenRuns(series).find((run) => atMs >= run.from && atMs < run.to) ?? null;
}

/** True when `atMs` lies in a stretch with no footage. */
export function noFootageAt(series: StripSeries, atMs: number): boolean {
  return series.gaps.some((gap) => atMs >= gap.fromMs && atMs < gap.toMs);
}

/** The moment at `fraction` along the span, kept inside it. */
export function timeAlong(span: StripSpan, fraction: number): number {
  const kept = Math.min(1, Math.max(0, fraction));
  return Math.round(span.fromMs + kept * (span.toMs - span.fromMs));
}
