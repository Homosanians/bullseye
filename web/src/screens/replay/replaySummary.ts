import type { TFunction } from 'i18next';
import { TRACE_GATE_DUE, type ReplayValues } from '../../api/types';
import { kindLabel } from '../../events/eventWords';
import type { ReplayTrace } from './replayTrace';
import { codeWords, holdWords } from './replayWords';

/*
 * The facts the panel's summary says, counted from the trace's codes (`summaryFacts`), and the
 * summary in words (`summarize`).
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

/** What the summary is told beside the trace: the 201's values, its notes and the stream read. */
export interface SummaryOf {
  settings: Pick<ReplayValues, 'minScore' | 'labels'>;
  notes: readonly string[];
  stream: string;
  /** The detector model the replay ran on, and live's; left out, the summary does not name them. */
  model?: string;
  liveModel?: string;
}

/** A score as the panel and the overlay write it: two decimals. */
const scoreWords = (value: number) => value.toFixed(2);

/** The code met most often, or null. */
function most(counts: Record<string, number>): string | null {
  let best: string | null = null;
  let bestCount = 0;
  for (const [code, count] of Object.entries(counts)) {
    if (count > bestCount) {
      best = code;
      bestCount = count;
    }
  }
  return best;
}

/** A reason's words inside a sentence: its first letter in lower case. */
const inSentence = (words: string) => words.charAt(0).toLocaleLowerCase() + words.slice(1);

/** A label inside a sentence ("a person"). */
const labelWords = (label: string) => kindLabel(label).toLocaleLowerCase();

/**
 * The summary in words, one sentence each (owner's answer: the summary is the main answer for a
 * non-technical owner): how many frames went to the detector, what it saw on them at what scores
 * against Least score, what was dropped and why, whether a track was confirmed and reported and
 * what most often held the others back, zone entries, and the footage that was missing.
 */
export function summarize(trace: ReplayTrace, of: SummaryOf, t: TFunction): string[] {
  const facts = summaryFacts(trace, of.settings);
  const sentences: string[] = [];
  const least = scoreWords(facts.leastScore);

  if (of.model !== undefined && of.liveModel !== undefined) {
    sentences.push(
      of.model === of.liveModel
        ? t('analysisReplay.summary.liveModel', { model: of.model })
        : t('analysisReplay.summary.model', { model: of.model, live: of.liveModel }),
    );
  }
  if (of.stream === 'main_full' || of.notes.includes('main_full_not_live')) {
    sentences.push(t('analysisReplay.summary.mainFull'));
  }
  if (facts.detectorFrames === 0) {
    sentences.push(t('analysisReplay.summary.noDetectorFrames'));
    const asleep = facts.gate.asleep ?? 0;
    if (asleep > 0) sentences.push(t('analysisReplay.summary.asleep', { frames: asleep }));
  } else {
    sentences.push(t('analysisReplay.summary.detectorFrames', { frames: facts.detectorFrames }));
    if (facts.sightings.length === 0) sentences.push(t('analysisReplay.summary.nothingSeen'));
    for (const sighting of facts.sightings) {
      const label = kindLabel(sighting.label);
      const seen = sighting.frames;
      if (sighting.low === sighting.high) {
        sentences.push(
          t('analysisReplay.summary.seenAt', { label, seen, score: scoreWords(sighting.low) }),
        );
        continue;
      }
      const values = {
        label,
        seen,
        low: scoreWords(sighting.low),
        high: scoreWords(sighting.high),
        least,
      };
      if (sighting.underLeast === sighting.frames) {
        sentences.push(t('analysisReplay.summary.seenUnder', values));
      } else if (sighting.underLeast > 0) {
        sentences.push(
          t('analysisReplay.summary.seenSome', { ...values, under: sighting.underLeast }),
        );
      } else {
        sentences.push(t('analysisReplay.summary.seen', values));
      }
    }
  }

  // A label seen that this camera does not look for (owner's answer 2: the replay still runs).
  const lookedFor = new Set(of.settings.labels);
  const notLooked = facts.sightings
    .filter((sighting) => !lookedFor.has(sighting.label))
    .map((sighting) => labelWords(sighting.label));
  if (notLooked.length > 0) {
    sentences.push(t('analysisReplay.summary.notLookedFor', { labels: notLooked.join(', ') }));
  }

  for (const [code, count] of Object.entries(facts.drops)) {
    sentences.push(
      t('analysisReplay.summary.dropped', {
        count,
        reason: inSentence(codeWords(t, 'filter', code)),
      }),
    );
  }

  if (facts.confirmed === 0) {
    sentences.push(t('analysisReplay.summary.noTrack'));
  } else {
    sentences.push(
      t('analysisReplay.summary.tracks', {
        confirmed: facts.confirmed,
        reported: facts.reported,
      }),
    );
    const hold = most(facts.holds);
    if (facts.neverReported.length > 0 && hold !== null) {
      sentences.push(
        t('analysisReplay.summary.neverReported', {
          count: facts.neverReported.length,
          reason: inSentence(holdWords(t, hold)),
        }),
      );
    }
  }
  if (facts.weakConfirmed > 0) {
    sentences.push(t('analysisReplay.summary.weakTracks', { count: facts.weakConfirmed }));
  }
  if (facts.zonesEntered + facts.zonesLeft > 0) {
    sentences.push(
      t('analysisReplay.summary.zones', { entered: facts.zonesEntered, left: facts.zonesLeft }),
    );
  }
  if (facts.gaps > 0) {
    sentences.push(
      t('analysisReplay.summary.gaps', {
        count: facts.gaps,
        seconds: Math.max(1, Math.round(facts.gapMs / 1000)),
      }),
    );
  }
  return sentences;
}
