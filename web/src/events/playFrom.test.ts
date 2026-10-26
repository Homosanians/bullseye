import { expect, test } from 'vitest';
import { EVENT_LEAD_IN_MS, playFromMs, skewWords } from './playFrom';

test('An_event_plays_from_its_start_less_the_lead_in', () => {
  expect(playFromMs(1_000_000)).toBe(1_000_000 - EVENT_LEAD_IN_MS);
});

test('A_clock_within_the_drift_limit_or_not_measured_is_not_said', () => {
  expect(skewWords(null)).toBeNull();
  expect(skewWords(0)).toBeNull();
  expect(skewWords(5_000)).toBeNull();
  expect(skewWords(-5_000)).toBeNull();
});

test('A_clock_further_off_is_said_in_whole_seconds_ahead_or_behind', () => {
  expect(skewWords(12_400)).toBe("Camera clock is 12 s ahead: the times here are the server's.");
  expect(skewWords(-90_600)).toBe("Camera clock is 91 s behind: the times here are the server's.");
});
