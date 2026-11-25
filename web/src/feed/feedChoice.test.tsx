import { act, renderHook } from '@testing-library/react';
import { afterEach, expect, test } from 'vitest';
import { useFeedChoice } from './feedChoice';

afterEach(() => {
  window.localStorage.clear();
});

// The owner's Dune detection (2026-11-25): the feed and the one camera's timeline each held
// their own copy of the choice, so a choice made in one left the other on its old list until a
// remount. One choice per user means one value every mounted view reads.
test('a choice made in one mounted view shows in another without a remount', () => {
  const feed = renderHook(() => useFeedChoice());
  const timeline = renderHook(() => useFeedChoice());
  expect(timeline.result.current[0]).toBe('detections');

  act(() => {
    feed.result.current[1]('filter:dune');
  });

  expect(feed.result.current[0]).toBe('filter:dune');
  expect(timeline.result.current[0]).toBe('filter:dune');

  act(() => {
    timeline.result.current[1]('all');
  });
  expect(feed.result.current[0]).toBe('all');
});

test('a choice made in another tab of this browser arrives without a remount', () => {
  const view = renderHook(() => useFeedChoice());
  expect(view.result.current[0]).toBe('detections');

  act(() => {
    window.localStorage.setItem('bullseye.feedChoice.', 'all');
    window.dispatchEvent(
      new StorageEvent('storage', { key: 'bullseye.feedChoice.', newValue: 'all' }),
    );
  });

  expect(view.result.current[0]).toBe('all');
});

test('a view mounted later reads the choice made before it', () => {
  const first = renderHook(() => useFeedChoice());
  act(() => {
    first.result.current[1]('all');
  });
  const later = renderHook(() => useFeedChoice());
  expect(later.result.current[0]).toBe('all');
});
