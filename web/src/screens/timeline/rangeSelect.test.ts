import { expect, test } from 'vitest';
import {
  AROUND_MS,
  MAX_CLIP_MS,
  defaultRange,
  edgeBounds,
  endAt,
  gapsIn,
  limitWords,
  moveEdge,
  moveSpan,
  nudgeEdge,
  startAt,
  zoomFor,
} from './rangeSelect';
import { formatLength } from '../cases/caseText';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const SECOND = 1000;
const MINUTE = 60 * SECOND;
const HOUR = 60 * MINUTE;
const bounds = { nowMs: NOW };
const at = (ms: number) => NOW - ms;

test('a range opens thirty seconds either side of the playhead, in whole seconds', () => {
  const playhead = at(HOUR) + 400;
  expect(defaultRange(playhead, bounds)).toEqual({
    startMs: at(HOUR) - AROUND_MS,
    endMs: at(HOUR) + AROUND_MS,
  });
});

test('a range opens clamped to the footage around the playhead and to now', () => {
  const footage = [{ startMs: at(HOUR) - 10 * SECOND, endMs: at(HOUR) + 5 * MINUTE }];
  expect(defaultRange(at(HOUR), bounds, footage)).toEqual({
    startMs: at(HOUR) - 10 * SECOND,
    endMs: at(HOUR) + AROUND_MS,
  });
  expect(defaultRange(NOW - 5 * SECOND, bounds)).toEqual({
    startMs: NOW - 35 * SECOND,
    endMs: NOW,
  });
});

test('a handle stops a second from the other end, at six hours, and at now', () => {
  const range = { startMs: at(HOUR), endMs: at(HOUR) + MINUTE };
  expect(moveEdge(range, 'start', range.endMs + MINUTE, bounds)).toEqual({
    range: { startMs: range.endMs - SECOND, endMs: range.endMs },
    limited: 'min',
  });
  expect(moveEdge(range, 'start', range.endMs - 7 * HOUR, bounds)).toEqual({
    range: { startMs: range.endMs - MAX_CLIP_MS, endMs: range.endMs },
    limited: 'max',
  });
  expect(moveEdge(range, 'end', NOW + MINUTE, bounds)).toEqual({
    range: { startMs: range.startMs, endMs: NOW },
    limited: 'now',
  });
  expect(moveEdge(range, 'end', range.startMs - MINUTE, bounds)).toEqual({
    range: { startMs: range.startMs, endMs: range.startMs + SECOND },
    limited: 'min',
  });
  expect(moveEdge(range, 'end', range.endMs + 2 * MINUTE + 300, bounds)).toEqual({
    range: { startMs: range.startMs, endMs: range.endMs + 2 * MINUTE },
    limited: null,
  });
});

test('the span moves whole, its length kept, and stops at now', () => {
  const range = { startMs: at(HOUR), endMs: at(HOUR) + MINUTE };
  expect(moveSpan(range, -10 * MINUTE + 200, bounds)).toEqual({
    range: { startMs: range.startMs - 10 * MINUTE, endMs: range.endMs - 10 * MINUTE },
    limited: null,
  });
  expect(moveSpan(range, 2 * HOUR, bounds)).toEqual({
    range: { startMs: NOW - MINUTE, endMs: NOW },
    limited: 'now',
  });
});

test('I sets the start at the playhead and O the end, taking the other end along past it', () => {
  const range = { startMs: at(HOUR), endMs: at(HOUR) + MINUTE };
  expect(startAt(range, at(HOUR) - MINUTE, bounds).range).toEqual({
    startMs: at(HOUR) - MINUTE,
    endMs: range.endMs,
  });
  expect(startAt(range, range.endMs + MINUTE, bounds).range).toEqual({
    startMs: range.endMs + MINUTE,
    endMs: range.endMs + MINUTE + 2 * AROUND_MS,
  });
  expect(endAt(range, range.endMs + MINUTE, bounds).range).toEqual({
    startMs: range.startMs,
    endMs: range.endMs + MINUTE,
  });
  expect(endAt(range, range.startMs - MINUTE, bounds).range).toEqual({
    startMs: range.startMs - MINUTE - 2 * AROUND_MS,
    endMs: range.startMs - MINUTE,
  });
  expect(startAt(range, range.endMs - 7 * HOUR, bounds)).toEqual({
    range: { startMs: range.endMs - 7 * HOUR, endMs: range.endMs - 7 * HOUR + MAX_CLIP_MS },
    limited: 'max',
  });
});

test('an arrow nudges a handle as a drag would, with the same stops', () => {
  const range = { startMs: at(HOUR), endMs: at(HOUR) + MINUTE };
  expect(nudgeEdge(range, 'start', -SECOND, bounds).range.startMs).toBe(range.startMs - SECOND);
  expect(nudgeEdge(range, 'end', 10 * SECOND, bounds).range.endMs).toBe(range.endMs + 10 * SECOND);
  expect(nudgeEdge({ startMs: NOW - MINUTE, endMs: NOW }, 'end', SECOND, bounds).limited).toBe(
    'now',
  );
});

test('the parts of the span with no footage are its gaps, only where the coverage is known', () => {
  const range = { startMs: at(HOUR), endMs: at(HOUR) + 10 * MINUTE };
  const footage = [
    { startMs: at(HOUR) - MINUTE, endMs: at(HOUR) + 2 * MINUTE },
    { startMs: at(HOUR) + 5 * MINUTE, endMs: at(HOUR) + 20 * MINUTE },
  ];
  expect(gapsIn(range, footage, { fromMs: at(2 * HOUR), toMs: NOW })).toEqual([
    { startMs: at(HOUR) + 2 * MINUTE, endMs: at(HOUR) + 5 * MINUTE },
  ]);
  // Past the window held nothing is known: that is not a gap.
  expect(gapsIn(range, [], { fromMs: at(2 * HOUR), toMs: at(HOUR) + 3 * MINUTE })).toEqual([
    { startMs: at(HOUR), endMs: at(HOUR) + 3 * MINUTE },
  ]);
  expect(gapsIn(range, [], null)).toEqual([]);
});

test('a length is said in hours, minutes and seconds', () => {
  expect(formatLength(45 * SECOND)).toBe('45 s');
  expect(formatLength(MINUTE)).toBe('1 min');
  expect(formatLength(MINUTE + 5 * SECOND)).toBe('1 min 5 s');
  expect(formatLength(2 * HOUR + 5 * MINUTE)).toBe('2 h 5 min');
  expect(formatLength(6 * HOUR)).toBe('6 h');
});

test('a range opens zoomed in until its span is at most a third of the scale', () => {
  const minute = { startMs: 0, endMs: MINUTE };
  expect(zoomFor(minute, 3)).toBe(0);
  expect(zoomFor({ startMs: 0, endMs: 20 * MINUTE }, 3)).toBe(3);
  expect(zoomFor({ startMs: 0, endMs: 20 * MINUTE }, 5)).toBe(3);
  // Never further out than it was.
  expect(zoomFor({ startMs: 0, endMs: 5 * HOUR }, 1)).toBe(1);
});

test('each handle reaches from its earliest to its latest with the other end held', () => {
  const range = { startMs: at(HOUR), endMs: at(HOUR) + MINUTE };
  expect(edgeBounds(range, 'start', bounds)).toEqual({
    minMs: range.endMs - MAX_CLIP_MS,
    maxMs: range.endMs - SECOND,
  });
  // Six hours after the start is later than now: now is the end's latest.
  expect(edgeBounds(range, 'end', bounds)).toEqual({ minMs: range.startMs + SECOND, maxMs: NOW });
  const old = { startMs: at(10 * HOUR), endMs: at(10 * HOUR) + MINUTE };
  expect(edgeBounds(old, 'end', bounds).maxMs).toBe(old.startMs + MAX_CLIP_MS);
});

test('a stopped handle says which limit it met', () => {
  expect(limitWords('max')).toBe('A clip is at most 6 hours.');
  expect(limitWords('now')).toBe('A clip can’t end in the future.');
  expect(limitWords(null)).toBeNull();
});
