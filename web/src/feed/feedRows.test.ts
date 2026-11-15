import { expect, test } from 'vitest';
import type { FeedRow } from '../api/types';
import { READ as PLATES } from '../modules/plates/reads';
import { READ as SMART_SEARCH } from '../modules/smart_search/reads';
import { foldReads, sameWords } from './feedRows';

test('a rule named as its camera is the same words, whatever the case and the spaces round them', () => {
  expect(sameWords('Dune', 'Dune')).toBe(true);
  expect(sameWords(' dune ', 'DUNE')).toBe(true);
  expect(sameWords('Front  door', 'front door')).toBe(true);
  expect(sameWords('Dune people', 'Dune')).toBe(false);
  expect(sameWords('Dune', '')).toBe(false);
  expect(sameWords(undefined, 'Dune')).toBe(false);
});

const eventRow = (id: string, objectId: string | null, kind: string): FeedRow => ({
  id,
  show: 'event',
  cameraId: 'gate',
  start: '2026-11-16T08:00:00.000Z',
  end: null,
  eventId: id,
  objectId,
  reviewItemId: null,
  source: 'server_analytics',
  kind,
  label: null,
  score: null,
  zones: [],
});

test('an appearance read adds no second card to its track', () => {
  const track = eventRow('e-person', 'o-1', 'person');
  const read = eventRow('e-appearance', 'o-1', 'appearance');
  const other = eventRow('e-person-2', 'o-2', 'person');
  expect(foldReads([read, track, other], SMART_SEARCH.owns)).toEqual([track, other]);
});

test('a read whose track is not listed keeps its card, and an alert row is never folded', () => {
  const read = eventRow('e-appearance', 'o-1', 'appearance');
  expect(foldReads([read], SMART_SEARCH.owns)).toEqual([read]);
  const alert: FeedRow = { ...read, show: 'alert' };
  const track = eventRow('e-person', 'o-1', 'person');
  expect(foldReads([alert, track], SMART_SEARCH.owns)).toEqual([alert, track]);
});

test('a plate read folds into its vehicle the same way', () => {
  const track = eventRow('e-vehicle', 'o-1', 'vehicle');
  const read = eventRow('e-plate', 'o-1', 'plate');
  expect(foldReads([read, track], PLATES.owns)).toEqual([track]);
  expect(foldReads([read, track], () => false)).toEqual([read, track]);
});
