import { TRACE_GATE_DUE, type ReplayValues } from '../../api/types';
import type { ReplayTrace } from './replayTrace';

/*
 * The facts the panel's summary says (Task 9b words them): what each stage did over the span,
 * counted from the trace's codes. Counts only; no words here.
 */

/** One label the detector saw: on how many of its frames, and its scores' span. */
export interface Sighting {
  label: string;
  frames: number;
  low: number;
  high: number;
  /** How many of those frames had the label's best box under the least score. */
  underLeast: number;
}

export interface ReplayFacts {
  /** Units the decode gate let through, and the ones it skipped. */
  decoded: number;
  skipped: number;
  /** Frames that went to the detector. */
  detectorFrames: number;
  /** The gate's verdicts by code (`TRACE_GATE_CODES`), due or not. */
  gate: Record<string, number>;
  /** Frames sent to the detector, by why (the due codes only). */
  dueBy: Record<string, number>;
  /** What the detector saw, by label, most frames first. */
  sightings: Sighting[];
  /** The least score in force: the replay's settings. */
  leastScore: number;
  /** Detections dropped before the tracker, by reason (`TRACE_DROP_CODES`). */
  drops: Record<string, number>;
  /** The camera's tracker's verdicts by code (`TRACE_ASSOCIATION_CODES`), and the weak tracker's. */
  associations: Record<string, number>;
  weakAssociations: Record<string, number>;
  /** The camera's tracks: confirmed, reported, and the confirmed ones never reported. */
  confirmed: number;
  reported: number;
  neverReported: number[];
  /** What held tracks back or ended them, by code (`TRACE_HOLD_CODES` but `none`). */
  holds: Record<string, number>;
  /** Weak tracks confirmed. */
  weakConfirmed: number;
  /** Zone entries and exits. */
  zonesEntered: number;
  zonesLeft: number;
  /** Spans with no footage, and their length in ms. */
  gaps: number;
  gapMs: number;
}

const tally = (counts: Record<string, number>, code: string) => {
  counts[code] = (counts[code] ?? 0) + 1;
};

/** The facts of a trace run with `settings` (the 201's values). */
export function summaryFacts(
  trace: ReplayTrace,
  settings: Pick<ReplayValues, 'minScore'>,
): ReplayFacts {
  const facts: ReplayFacts = {
    decoded: 0,
    skipped: 0,
    detectorFrames: 0,
    gate: {},
    dueBy: {},
    sightings: [],
    leastScore: settings.minScore,
    drops: {},
    associations: {},
    weakAssociations: {},
    confirmed: 0,
    reported: 0,
    neverReported: [],
    holds: {},
    weakConfirmed: 0,
    zonesEntered: 0,
    zonesLeft: 0,
    gaps: 0,
    gapMs: 0,
  };
  const sightings = new Map<string, Sighting>();
  const confirmed = new Set<number>();
  const reported = new Set<number>();

  for (const frame of trace.allFrames()) {
    if (frame.decoded === true) facts.decoded += 1;
    if (frame.decoded === false) facts.skipped += 1;
    if (frame.gate) {
      tally(facts.gate, frame.gate.code);
      if (TRACE_GATE_DUE.includes(frame.gate.code)) tally(facts.dueBy, frame.gate.code);
    }
    if (frame.detector) {
      facts.detectorFrames += 1;
      // Each label once per frame, at its best box.
      const best = new Map<string, number>();
      for (const box of frame.detector.boxes ?? []) {
        best.set(box.label, Math.max(best.get(box.label) ?? 0, box.score));
      }
      for (const [label, score] of best) {
        const sighting = sightings.get(label) ?? {
          label,
          frames: 0,
          low: score,
          high: score,
          underLeast: 0,
        };
        sighting.frames += 1;
        sighting.low = Math.min(sighting.low, score);
        sighting.high = Math.max(sighting.high, score);
        if (score < settings.minScore) sighting.underLeast += 1;
        sightings.set(label, sighting);
      }
    }
    for (const record of frame.dropped) tally(facts.drops, record.code);
    for (const record of frame.tracker) tally(facts.associations, record.code);
    for (const record of frame.weakTracker) tally(facts.weakAssociations, record.code);
    for (const record of frame.tracks) {
      const number = record.track ?? 0;
      if (record.hold !== undefined && record.hold !== '' && record.hold !== 'none') {
        tally(facts.holds, record.hold);
      }
      if (record.weak === true) {
        if (record.code === 'confirmed') facts.weakConfirmed += 1;
        continue;
      }
      if (record.code === 'confirmed') confirmed.add(number);
      if (record.code === 'reported') reported.add(number);
    }
    for (const record of frame.zones) {
      if (record.code === 'entered') facts.zonesEntered += 1;
      if (record.code === 'left') facts.zonesLeft += 1;
    }
  }

  facts.sightings = [...sightings.values()].sort(
    (a, b) => b.frames - a.frames || a.label.localeCompare(b.label),
  );
  facts.confirmed = confirmed.size;
  facts.reported = reported.size;
  facts.neverReported = [...confirmed].filter((number) => !reported.has(number));
  const gaps = trace.gaps();
  facts.gaps = gaps.length;
  facts.gapMs = gaps.reduce((sum, gap) => sum + (gap.toMs - gap.fromMs), 0);
  return facts;
}
