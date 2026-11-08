import { describe, expect, test } from 'vitest';
import { mockPasses, mockWeakEvents } from './mockFilters';
import type { FilterConditions } from './types';

const weak = {
  cameraId: 'cam-1',
  source: 'server_analytics',
  kind: 'person',
  label: 'person',
  score: 0.25,
  start: '2026-11-08T10:00:00.000Z',
  weak: true,
};

const of = (...all: FilterConditions['all']): FilterConditions => ({ version: 1, all });

describe('weak detections in the mock (F7)', () => {
  test('pass only a filter whose label condition asks for a confidence of its own', () => {
    expect(mockPasses(of(), weak)).toBe(false);
    expect(mockPasses(of({ kind: 'camera', include: ['cam-1'], leaveOut: [] }), weak)).toBe(false);
    expect(mockPasses(of({ kind: 'label', include: ['person'], leaveOut: [] }), weak)).toBe(false);
    expect(
      mockPasses(
        of({ kind: 'label', include: ['person'], leaveOut: [], minConfidence: 0.2 }),
        weak,
      ),
    ).toBe(true);
    expect(
      mockPasses(
        of({ kind: 'label', include: ['person'], leaveOut: [], minConfidence: 0.3 }),
        weak,
      ),
    ).toBe(false);
  });

  test('an OR group decides per group', () => {
    const anyOf = of({
      kind: 'any_of',
      groups: [
        [{ kind: 'camera', include: ['cam-1'], leaveOut: [] }],
        [{ kind: 'label', include: ['car'], leaveOut: [], minConfidence: 0.1 }],
      ],
    });
    expect(mockPasses(anyOf, weak)).toBe(false);
    expect(mockPasses(anyOf, { ...weak, kind: 'car', label: 'car' })).toBe(true);
  });

  test('the demo has a few, none without a camera', () => {
    expect(mockWeakEvents(Date.parse('2026-11-08T12:00:00Z'), 'cam-1')).toHaveLength(3);
    expect(mockWeakEvents(Date.parse('2026-11-08T12:00:00Z'), null)).toEqual([]);
  });
});
