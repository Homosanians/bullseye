import i18next from 'i18next';
import { expect, test } from 'vitest';
import { mockReplayMessages } from '../../api/mockReplay';
import type { TraceBox, TraceRecord } from '../../api/types';
import { ReplayTrace } from './replayTrace';
import { summarize, summaryFacts } from './replaySummary';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);

const person = (score: number): TraceBox => ({
  x1: 0.1,
  y1: 0.1,
  x2: 0.2,
  y2: 0.4,
  score,
  label: 'person',
  code: '',
  track: 0,
});

/** Nine frames to the detector; a person on six of them at 0.42 to 0.55, under Least score 0.6. */
function underLeast(): ReplayTrace {
  const records: TraceRecord[] = [];
  for (let index = 0; index < 12; index += 1) {
    const atMs = T0 + index * 100;
    const due = index < 9;
    records.push(
      { atMs, stage: 'decode', code: 'decoded' },
      { atMs, stage: 'gate', code: due ? 'motion' : 'asleep' },
    );
    if (!due) continue;
    const boxes = index < 6 ? [person(0.42 + index * 0.026)] : [];
    records.push({ atMs, stage: 'detector', code: 'detected', value: 0, line: 0.6, boxes });
    if (index < 6) records.push({ atMs, stage: 'tracker', code: 'unmatched_low', boxes });
  }
  const trace = new ReplayTrace('sub', 0);
  trace.add(records, T0 + 1200);
  return trace;
}

test('the facts count detector frames, sightings, the score span against Least score and confirmed tracks', () => {
  const facts = summaryFacts(underLeast(), { minScore: 0.6 });
  expect(facts.decoded).toBe(12);
  expect(facts.detectorFrames).toBe(9);
  expect(facts.gate).toEqual({ motion: 9, asleep: 3 });
  expect(facts.dueBy).toEqual({ motion: 9 });
  expect(facts.leastScore).toBe(0.6);
  expect(facts.sightings).toHaveLength(1);
  expect(facts.sightings[0]).toMatchObject({ label: 'person', frames: 6, underLeast: 6 });
  expect(facts.sightings[0]?.low).toBeCloseTo(0.42);
  expect(facts.sightings[0]?.high).toBeCloseTo(0.55);
  expect(facts.associations).toEqual({ unmatched_low: 6 });
  expect(facts.confirmed).toBe(0);
  expect(facts.reported).toBe(0);
});

test('the facts of the canned trace: tracks confirmed, reported, held, and the gap', () => {
  const trace = new ReplayTrace('sub', 0);
  for (const message of mockReplayMessages('r1', T0, {
    minScore: 0.6,
    minBoxHeight: 3,
    motionSensitivity: 50,
    rateFps: 5,
    labels: ['person', 'vehicle'],
    keepWeak: false,
  })) {
    if (message.records) trace.add(message.records, message.reachedMs);
  }
  const facts = summaryFacts(trace, { minScore: 0.6 });
  expect(facts.confirmed).toBe(4);
  expect(facts.reported).toBe(3);
  // Track 3 parked before it was reported.
  expect(facts.neverReported).toEqual([3]);
  expect(facts.weakConfirmed).toBe(1);
  expect(Object.keys(facts.holds).sort()).toEqual([
    'ended_by_ptz',
    'excluded',
    'label_not_looked_for',
    'merged_into_live',
    'not_moved',
    'ptz_away',
    'relabelled',
  ]);
  expect(Object.keys(facts.drops).sort()).toEqual([
    'label_not_looked_for',
    'stationary',
    'too_small',
  ]);
  expect(facts.zonesEntered).toBe(1);
  expect(facts.zonesLeft).toBe(1);
  expect(facts.skipped).toBe(20);
  expect(facts.gaps).toBe(1);
  expect(facts.gapMs).toBe(2100);
  expect(facts.sightings.map((one) => one.label)).toContain('person');
});

const t = i18next.t.bind(i18next);

test('the summary counts detector frames, sightings, the score span against Least score and confirmed tracks', () => {
  const sentences = summarize(
    underLeast(),
    { settings: { minScore: 0.6, labels: ['person'] }, notes: [], stream: 'sub' },
    t,
  );
  expect(sentences).toEqual([
    '9 frames went to the detector.',
    'Person: seen on 6 of them at 0.42 to 0.55, under Least score 0.60.',
    'No track was confirmed.',
  ]);
});

test('the summary says when live does not work this way', () => {
  const sentences = summarize(
    underLeast(),
    { settings: { minScore: 0.6, labels: [] }, notes: ['main_full_not_live'], stream: 'main_full' },
    t,
  );
  expect(sentences[0]).toBe(
    'This replay read the main stream at full size: live analysis does not work this way.',
  );
  // A label this camera does not look for is said too (owner's answer 2).
  expect(sentences).toContain(
    'This camera does not look for person: live would not have reported it.',
  );
});

test('the summary of the canned trace says what was dropped, what held a track back and the gap', () => {
  const trace = new ReplayTrace('sub', 0);
  for (const message of mockReplayMessages('r1', T0, {
    minScore: 0.6,
    minBoxHeight: 3,
    motionSensitivity: 50,
    rateFps: 5,
    labels: ['person', 'vehicle'],
    keepWeak: false,
  })) {
    if (message.records) trace.add(message.records, message.reachedMs);
  }
  const sentences = summarize(
    trace,
    { settings: { minScore: 0.6, labels: ['person', 'vehicle'] }, notes: [], stream: 'sub' },
    t,
  );
  expect(sentences).toContain('3 tracks were confirmed and 2 were reported.');
  expect(sentences.some((one) => one.endsWith('dropped: smaller than Smallest object.'))).toBe(
    true,
  );
  expect(sentences.some((one) => one.startsWith('1 confirmed track was never reported.'))).toBe(
    true,
  );
  expect(sentences).toContain('1 stretch of the span had no footage (2 seconds).');
  // Words only: no code is ever said.
  expect(sentences.join(' ')).not.toMatch(/[a-z]+_[a-z]+/);
});

test('the summary says first which model the replay ran on, and that live keeps its own', () => {
  const of = { settings: { minScore: 0.6, labels: ['person'] }, notes: [], stream: 'sub' };
  expect(summarize(underLeast(), { ...of, model: 'yolo26s', liveModel: 'yolo26n' }, t)[0]).toBe(
    'This replay ran on yolo26s. Live detection still runs yolo26n.',
  );
  expect(summarize(underLeast(), { ...of, model: 'yolo26n', liveModel: 'yolo26n' }, t)[0]).toBe(
    'This replay ran on yolo26n, the live model.',
  );
});
