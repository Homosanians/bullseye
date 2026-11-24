import i18next from 'i18next';
import { expect, test } from 'vitest';
import {
  REPLAY_END_REASONS,
  REPLAY_END_STATES,
  REPLAY_NOTES,
  REPLAY_STREAMS,
  TRACE_ASSOCIATION_CODES,
  TRACE_DECODE_CODES,
  TRACE_DETECTOR_CODES,
  TRACE_DROP_CODES,
  TRACE_GAP_CODES,
  TRACE_GATE_CODES,
  TRACE_HOLD_CODES,
  TRACE_MOTION_CODES,
  TRACE_STAGES,
  TRACE_TRACK_CODES,
  TRACE_ZONE_CODES,
} from '../../api/types';
import { REPLAY_REFUSALS } from './useReplay';
import {
  codeWords,
  errorWords,
  holdWords,
  noteWords,
  partlyReadWords,
  stageWords,
  stateWords,
  streamWords,
} from './replayWords';

const t = i18next.getFixedT(null, 'core');
const OTHER = t('analysisReplay.other');

test('every stage and every code of its stage has its own words', () => {
  const byStage: [string, readonly string[]][] = [
    ['decode', TRACE_DECODE_CODES],
    ['motion', TRACE_MOTION_CODES],
    ['gate', TRACE_GATE_CODES],
    ['detector', TRACE_DETECTOR_CODES],
    ['filter', TRACE_DROP_CODES],
    ['tracker', TRACE_ASSOCIATION_CODES],
    ['weak_tracker', TRACE_ASSOCIATION_CODES],
    ['track', TRACE_TRACK_CODES],
    ['zone', TRACE_ZONE_CODES],
    ['gap', TRACE_GAP_CODES],
  ];
  for (const stage of TRACE_STAGES) expect(stageWords(t, stage)).not.toBe(OTHER);
  for (const [stage, codes] of byStage) {
    for (const code of codes) {
      const words = codeWords(t, stage, code);
      expect(words, `${stage}/${code}`).not.toBe(OTHER);
      expect(words).not.toContain('_');
    }
  }
  for (const hold of TRACE_HOLD_CODES) expect(holdWords(t, hold)).not.toBe(OTHER);
  for (const stream of REPLAY_STREAMS) expect(streamWords(t, stream)).not.toBe(OTHER);
  for (const note of REPLAY_NOTES) expect(noteWords(t, note)).not.toBe(OTHER);
});

test('a code is worded by its stage first: motion the stage, the state and the gate cause differ', () => {
  expect(stageWords(t, 'motion')).toBe('Motion');
  expect(codeWords(t, 'gate', 'motion')).toBe('Sent to the detector: motion woke it');
  expect(codeWords(t, 'motion', 'active')).toBe('Motion over the wake line');
  expect(codeWords(t, 'tracker', 'under_new_track')).toBe(
    'Under the new-track score (Least score + 0.1)',
  );
});

test('unknown codes read as Other, and a code is never worded by another stage', () => {
  expect(codeWords(t, 'gate', 'sunrise')).toBe('Other');
  expect(codeWords(t, 'plates', 'read')).toBe('Other');
  expect(stageWords(t, 'plates')).toBe('Other');
  expect(holdWords(t, 'parked_forever')).toBe('Other');
  expect(streamWords(t, 'third')).toBe('Other');
  expect(noteWords(t, 'new_note')).toBe('Other');
  expect(stateWords(t, 'paused')).toBe('Other');
  // Known codes, of other stages.
  expect(codeWords(t, 'gate', 'entered')).toBe('Other');
  expect(codeWords(t, 'track', 'matched_high')).toBe('Other');
  expect(codeWords(t, 'plates', 'merged_into_live')).toBe('Other');
});

test('the end states, a partly read span, a busy reader and a main stream not recorded have words', () => {
  for (const state of REPLAY_END_STATES) expect(stateWords(t, state)).not.toBe('Other');
  expect(partlyReadWords(t)).toBe('Only part of this span was read');
  expect(errorWords(t, { reason: 'read_busy' })).toBe(
    'Recordings are busy being read; try again in a minute',
  );
  expect(errorWords(t, { reason: 'none' })).toBe('The main stream was not recorded for this span');
  expect(streamWords(t, 'none')).toBe('The main stream was not recorded for this span');
  expect(codeWords(t, 'motion', 'settling')).toBe(
    'A sudden change of light (a floodlight, or the camera switching day and night)',
  );
});

test('refusals and end reasons are said in words, with who and how long', () => {
  for (const reason of [...REPLAY_REFUSALS, ...REPLAY_END_REASONS]) {
    expect(errorWords(t, { reason }), reason).not.toContain('_');
  }
  expect(errorWords(t, { reason: 'replay_busy', replayingUser: 'Dana' })).toBe(
    'Dana is replaying now',
  );
  // No name (Bullseye's own replay still ending): never " is replaying now".
  expect(errorWords(t, { reason: 'replay_busy' })).toBe('Another replay is running');
  expect(errorWords(t, { reason: 'replay_too_long', maxSeconds: 120 })).toBe(
    'A replay takes at most 120 seconds',
  );
  expect(errorWords(t, { reason: '' })).toBe('The replay stopped');
  expect(noteWords(t, 'main_scaled', { width: 640, height: 360 })).toBe(
    'Main stream, scaled to 640×360; live analysed the sub stream',
  );
});
