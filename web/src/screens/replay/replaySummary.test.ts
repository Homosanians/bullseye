import { expect, test } from 'vitest';
import { mockReplayMessages } from '../../api/mockReplay';
import type { TraceBox, TraceRecord } from '../../api/types';
import { ReplayTrace } from './replayTrace';
import { summaryFacts } from './replaySummary';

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

test('the facts count detector frames, sightings, the score span against Least score and confirmed tracks', () => {
  const records: TraceRecord[] = [];
  // Nine frames to the detector; a person on six of them at 0.42 to 0.55, under Least score 0.6.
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

  const facts = summaryFacts(trace, { minScore: 0.6 });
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
  expect(facts.confirmed).toBe(3);
  expect(facts.reported).toBe(2);
  // Track 3 parked before it was reported.
  expect(facts.neverReported).toEqual([3]);
  expect(facts.weakConfirmed).toBe(1);
  expect(Object.keys(facts.holds).sort()).toEqual([
    'ended_by_ptz',
    'excluded',
    'merged_into_live',
    'not_moved',
    'ptz_away',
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
  expect(facts.gapMs).toBe(2000);
  expect(facts.sightings.map((one) => one.label)).toContain('person');
});
