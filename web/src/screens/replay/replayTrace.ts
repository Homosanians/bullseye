import { TRACE_GATE_DUE, type TraceRecord } from '../../api/types';

/*
 * An analysis replay's trace as the screens read it (the records are the box's truth,
 * as it sent them; this only indexes them). Records are stamped with the frame's own time on the
 * stream the replay read; the player may show the other stream, so every time the screens draw
 * goes through `traceToPlayerMs` with the camera's sub-to-main offset (main = sub + offset).
 */

/** The player's two streams. */
export type PlayerStream = 'main' | 'sub';

/** The stream a replay read, as the player's: `main_scaled` and `main_full` are main footage. */
export function playerStreamOf(traceStream: string): PlayerStream {
  return traceStream === 'sub' ? 'sub' : 'main';
}

/**
 * A trace time on the stream read as a time on the player's stream: main = sub + offset. An
 * unmeasured offset (null) draws at zero; `alignmentNote` says so.
 */
export function traceToPlayerMs(
  atMs: number,
  traceStream: string,
  playerStream: PlayerStream,
  offsetMs: number | null,
): number {
  const read = playerStreamOf(traceStream);
  if (read === playerStream) return atMs;
  const offset = offsetMs ?? 0;
  return read === 'sub' ? atMs + offset : atMs - offset;
}

/** `offset_unmeasured` when the player shows the other stream and the offset is not measured: boxes may lead or trail. */
export function alignmentNote(
  traceStream: string,
  playerStream: PlayerStream,
  offsetMs: number | null,
): 'offset_unmeasured' | null {
  return offsetMs === null && playerStreamOf(traceStream) !== playerStream
    ? 'offset_unmeasured'
    : null;
}

/** Every record of one frame, by stage. Times are the trace's own (the stream read). */
export interface FrameTrace {
  atMs: number;
  records: TraceRecord[];
  /** True when the decode gate let the unit through, false when it skipped it, null when no decode record came. */
  decoded: boolean | null;
  gate: TraceRecord | null;
  motion: TraceRecord | null;
  detector: TraceRecord | null;
  /** Detections dropped before the tracker, each with its reason. */
  dropped: TraceRecord[];
  /** What the camera's tracker did with each detection. */
  tracker: TraceRecord[];
  /** What the weak tracker did (detections under the least score, kept weak). */
  weakTracker: TraceRecord[];
  /** Track changes. */
  tracks: TraceRecord[];
  zones: TraceRecord[];
}

/**
 * A span with no footage, in trace time. Its `gap` record sits at the last frame before it, and its
 * `value` is the gap's length in seconds; a record without one runs to the next frame, or to how
 * far the replay reached.
 */
export interface TraceGap {
  fromMs: number;
  toMs: number;
}

/** A track's life on the strip. Times are the player's. */
export interface StripTrack {
  track: number;
  weak: boolean;
  fromMs: number;
  toMs: number;
  confirmedMs: number | null;
  reportedMs: number | null;
  /** The `TRACE_HOLD_CODES` its records gave, in order, without `none`. */
  holds: string[];
  /** The code its last track record gave (`ended`, `remembered`, …), or null while it lives on. */
  endedAs: string | null;
  /** Its box's label (the last one its boxes gave), or null when no box of it came. */
  label: string | null;
  /** Its box's score on each frame its tracker matched it, in time order. */
  scores: { atMs: number; score: number }[];
  /** The zones it entered, each once, at its first entry, in order. */
  zones: { zoneId: string; atMs: number }[];
}

/** What the strip under the timeline draws, in the player's time. */
export interface StripSeries {
  /** How far the replay has got, in the player's time; null before the first batch. */
  reachedMs: number | null;
  /** Each motion sample's changed share against its wake line, and its state (`TRACE_MOTION_CODES`). */
  motion: { atMs: number; share: number; wake: number; state: string }[];
  /** The gate's runs: consecutive frames with the same verdict, `due` when the frame went to the detector. */
  gate: { fromMs: number; toMs: number; cause: string; due: boolean }[];
  /** The frames that went to the detector, each with its best score, that box's label, and the least score. */
  detector: { atMs: number; best: number | null; label: string | null; least: number | null }[];
  tracks: StripTrack[];
  gaps: TraceGap[];
}

/** The typical time between frames when too few have come to tell. */
const DEFAULT_FRAME_MS = 100;

function emptyFrame(atMs: number): FrameTrace {
  return {
    atMs,
    records: [],
    decoded: null,
    gate: null,
    motion: null,
    detector: null,
    dropped: [],
    tracker: [],
    weakTracker: [],
    tracks: [],
    zones: [],
  };
}

function file(frame: FrameTrace, record: TraceRecord) {
  frame.records.push(record);
  switch (record.stage) {
    case 'decode':
      frame.decoded = record.code === 'decoded';
      break;
    case 'gate':
      frame.gate = record;
      break;
    case 'motion':
      frame.motion = record;
      break;
    case 'detector':
      frame.detector = record;
      break;
    case 'filter':
      frame.dropped.push(record);
      break;
    case 'tracker':
      frame.tracker.push(record);
      break;
    case 'weak_tracker':
      frame.weakTracker.push(record);
      break;
    case 'track':
      frame.tracks.push(record);
      break;
    case 'zone':
      frame.zones.push(record);
      break;
    default:
      // A stage this build does not know: kept in `records`, drawn nowhere.
      break;
  }
}

/** The index of the first time in `sorted` at or after `atMs`. */
function lowerBound(sorted: number[], atMs: number): number {
  let low = 0;
  let high = sorted.length;
  while (low < high) {
    const middle = (low + high) >> 1;
    if ((sorted[middle] ?? 0) < atMs) low = middle + 1;
    else high = middle;
  }
  return low;
}

/**
 * One replay's trace, filled in as its batches arrive. `version` grows with each change, so a
 * screen can tell it changed; `series` is worked out again only then.
 */
export class ReplayTrace {
  /** The stream the replay read (`sub`, `main_scaled`, `main_full`). */
  readonly stream: string;
  /** The camera's sub-to-main offset; null while unmeasured. */
  readonly offsetMs: number | null;
  private readonly frames = new Map<number, FrameTrace>();
  private readonly times: number[] = [];
  /** Each gap record: where it sits (the last frame before the gap) and its length in seconds, when given. */
  private readonly gapStarts: { fromMs: number; seconds: number | null }[] = [];
  private reached: number | null = null;
  private frameMs = DEFAULT_FRAME_MS;
  private changes = 0;
  private cached: { key: string; series: StripSeries } | null = null;

  constructor(stream = 'sub', offsetMs: number | null = null) {
    this.stream = stream;
    this.offsetMs = offsetMs;
  }

  get version(): number {
    return this.changes;
  }

  /** How far the replay has got, in trace time; null before the first batch. */
  get reachedMs(): number | null {
    return this.reached;
  }

  /** Adds a batch's records and how far it reached. */
  add(records: readonly TraceRecord[], reachedMs?: number): void {
    for (const record of records) {
      if (record.stage === 'gap') {
        this.gapStarts.push({ fromMs: record.atMs, seconds: record.value ?? null });
        continue;
      }
      let frame = this.frames.get(record.atMs);
      if (!frame) {
        frame = emptyFrame(record.atMs);
        this.frames.set(record.atMs, frame);
        this.times.splice(lowerBound(this.times, record.atMs), 0, record.atMs);
      }
      file(frame, record);
    }
    if (reachedMs !== undefined) this.reached = Math.max(this.reached ?? reachedMs, reachedMs);
    this.gapStarts.sort((a, b) => a.fromMs - b.fromMs);
    this.frameMs = this.typicalFrameMs();
    this.changes += 1;
  }

  /** The frames, in time order (trace time). */
  allFrames(): FrameTrace[] {
    return this.times.flatMap((atMs) => this.frames.get(atMs) ?? []);
  }

  /** The spans with no footage, in trace time. */
  gaps(): TraceGap[] {
    return this.gapStarts.map(({ fromMs, seconds }) => {
      if (seconds !== null) return { fromMs, toMs: fromMs + seconds * 1000 };
      // A gap record without its length: to the next frame after it, or as far as the replay got.
      const next = this.times[lowerBound(this.times, fromMs + 1)];
      return { fromMs, toMs: next ?? this.reached ?? fromMs };
    });
  }

  /** The time to draw a trace time at on the player's stream. */
  toPlayer(atMs: number, playerStream: PlayerStream): number {
    return traceToPlayerMs(atMs, this.stream, playerStream, this.offsetMs);
  }

  /** `offset_unmeasured` when boxes drawn on this player stream may lead or trail. */
  alignmentNote(playerStream: PlayerStream): 'offset_unmeasured' | null {
    return alignmentNote(this.stream, playerStream, this.offsetMs);
  }

  /**
   * The frame the player shows at `playerMs`: the nearest frame within half a frame interval,
   * or null (between frames of a gap, or before the replay got there).
   */
  at(playerMs: number, playerStream: PlayerStream): FrameTrace | null {
    if (this.times.length === 0) return null;
    // The inverse of toPlayer: the offset moves every time alike.
    const atMs = playerMs - this.toPlayer(0, playerStream);
    const index = lowerBound(this.times, atMs);
    const candidates = [this.times[index - 1], this.times[index]].filter(
      (time): time is number => time !== undefined,
    );
    let best: number | null = null;
    for (const time of candidates) {
      if (best === null || Math.abs(time - atMs) < Math.abs(best - atMs)) best = time;
    }
    if (best === null || Math.abs(best - atMs) > this.frameMs / 2) return null;
    return this.frames.get(best) ?? null;
  }

  /** The time between frames: the median step between consecutive frames. */
  private typicalFrameMs(): number {
    if (this.times.length < 2) return DEFAULT_FRAME_MS;
    const steps: number[] = [];
    for (let index = 1; index < this.times.length; index += 1) {
      steps.push((this.times[index] ?? 0) - (this.times[index - 1] ?? 0));
    }
    steps.sort((a, b) => a - b);
    return steps[steps.length >> 1] ?? DEFAULT_FRAME_MS;
  }

  /** What the strip draws, in the player's time. */
  series(playerStream: PlayerStream = playerStreamOf(this.stream)): StripSeries {
    const key = `${String(this.changes)}:${playerStream}`;
    if (this.cached?.key === key) return this.cached.series;
    const to = (atMs: number) => this.toPlayer(atMs, playerStream);

    const motion: StripSeries['motion'] = [];
    const gate: StripSeries['gate'] = [];
    const detector: StripSeries['detector'] = [];
    const tracks = new Map<string, StripTrack>();

    for (const frame of this.allFrames()) {
      const atMs = to(frame.atMs);
      if (frame.motion) {
        motion.push({
          atMs,
          share: frame.motion.value ?? 0,
          wake: frame.motion.line ?? 0,
          state: frame.motion.code,
        });
      }
      if (frame.gate) {
        const cause = frame.gate.code;
        const due = TRACE_GATE_DUE.includes(cause);
        const last = gate.at(-1);
        if (last?.cause === cause) last.toMs = atMs + this.frameMs;
        else gate.push({ fromMs: atMs, toMs: atMs + this.frameMs, cause, due });
      }
      if (frame.detector) {
        let top: { score: number; label: string } | null = null;
        for (const box of frame.detector.boxes ?? []) {
          if (top === null || box.score > top.score) top = box;
        }
        detector.push({
          atMs,
          best: frame.detector.value ?? null,
          label: top?.label ?? null,
          least: frame.detector.line ?? null,
        });
      }
      for (const record of [...frame.tracker, ...frame.weakTracker, ...frame.tracks]) {
        const number = record.track ?? 0;
        if (number === 0) continue;
        const weak = record.weak === true || record.stage === 'weak_tracker';
        const id = `${weak ? 'w' : 'c'}${String(number)}`;
        let track = tracks.get(id);
        if (!track) {
          track = {
            track: number,
            weak,
            fromMs: atMs,
            toMs: atMs,
            confirmedMs: null,
            reportedMs: null,
            holds: [],
            endedAs: null,
            label: null,
            scores: [],
            zones: [],
          };
          tracks.set(id, track);
        }
        track.toMs = Math.max(track.toMs, atMs);
        const boxes = record.boxes ?? [];
        const box =
          boxes.find((one) => one.track === number) ?? (boxes.length === 1 ? boxes[0] : undefined);
        if (box !== undefined) {
          if (box.label !== '') track.label = box.label;
          if (track.scores.at(-1)?.atMs !== atMs) track.scores.push({ atMs, score: box.score });
        }
        if (record.stage !== 'track') continue;
        if (record.code === 'confirmed') track.confirmedMs ??= atMs;
        if (record.code === 'reported') track.reportedMs ??= atMs;
        if (record.code === 'ended' || record.code === 'remembered') track.endedAs = record.code;
        if (record.hold !== undefined && record.hold !== 'none' && record.hold !== '') {
          if (track.holds.at(-1) !== record.hold) track.holds.push(record.hold);
        }
      }
      for (const record of frame.zones) {
        const track = tracks.get(`${record.weak === true ? 'w' : 'c'}${String(record.track ?? 0)}`);
        const zoneId = record.zoneId ?? '';
        if (record.code !== 'entered' || track === undefined || zoneId === '') continue;
        if (!track.zones.some((zone) => zone.zoneId === zoneId)) track.zones.push({ zoneId, atMs });
      }
    }

    const series: StripSeries = {
      reachedMs: this.reached === null ? null : to(this.reached),
      motion,
      gate,
      detector,
      tracks: [...tracks.values()],
      gaps: this.gaps().map((gap) => ({ fromMs: to(gap.fromMs), toMs: to(gap.toMs) })),
    };
    this.cached = { key, series };
    return series;
  }
}
